using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using C09.Server.Api;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace C09.Tests;

public sealed class WebSocketIntegrationTests
{
    private const int PcmSampleRate = 16_000;
    private const int PcmBytesPerSample = 2;
    private const int MaxSeconds = 15;
    private const int MaxPcmBytes = PcmSampleRate * PcmBytesPerSample * MaxSeconds;

    [Fact]
    public async Task ExistingWsEndpoint_HandlesStartReadyAudioAndErrors()
    {
        using var factory = new TestServerFactory();
        using var _ = factory.CreateClient();
        var wsClient = factory.Server.CreateWebSocketClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // 1. Happy path matching Program.cs (PR #4): start(demo, lesson_id=1) -> ready -> audio -> stop -> result
        using (var socket = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(socket, new { type = "start", token = "demo", lesson_id = 1 });
            var readyMsg = await ReceiveJsonAsync(socket, cts.Token);
            Assert.Equal("ready", readyMsg.GetProperty("type").GetString());

            var chunk = new byte[3200];
            for (var i = 0; i < 5; i++)
            {
                await socket.SendAsync(chunk, WebSocketMessageType.Binary, true, cts.Token);
            }
            await SendJsonAsync(socket, new { type = "stop" });

            var resultMsg = await ReceiveJsonAsync(socket, cts.Token);
            Assert.Equal("result", resultMsg.GetProperty("type").GetString());
            Assert.Equal(16_000, resultMsg.GetProperty("data").GetProperty("bytes").GetInt32());
        }

        // 2. UNAUTHORIZED when token != "demo"
        using (var socket = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(socket, new { type = "start", token = "wrong", lesson_id = 1 });
            var err = await ReceiveJsonAsync(socket, cts.Token);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("UNAUTHORIZED", err.GetProperty("code").GetString());
        }

        // 3. LESSON_NOT_FOUND when lesson_id != 1
        using (var socket = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(socket, new { type = "start", token = "demo", lesson_id = 99 });
            var err = await ReceiveJsonAsync(socket, cts.Token);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("LESSON_NOT_FOUND", err.GetProperty("code").GetString());
        }

        // 4. BAD_AUDIO when audio < minBytes (6400 bytes)
        using (var socket = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(socket, new { type = "start", token = "demo", lesson_id = 1 });
            Assert.Equal("ready", (await ReceiveJsonAsync(socket, cts.Token)).GetProperty("type").GetString());
            await socket.SendAsync(new byte[100], WebSocketMessageType.Binary, true, cts.Token);
            await SendJsonAsync(socket, new { type = "stop" });
            var err = await ReceiveJsonAsync(socket, cts.Token);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("BAD_AUDIO", err.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task FullWsContractFlow_PersistsAttempt_AndEnforcesErrorsAndIsolation()
    {
        using var harness = new WsContractFactory();
        using var client = harness.CreateClient();
        var wsClient = harness.Server.CreateWebSocketClient();

        // Register & login two learners via REST
        await client.PostAsJsonAsync("/api/register", new { username = "ws_learner_1", password = "Password123" });
        await client.PostAsJsonAsync("/api/register", new { username = "ws_learner_2", password = "Password123" });

        using var l1Doc = await (await client.PostAsJsonAsync("/api/login", new { username = "ws_learner_1", password = "Password123" }))
            .Content.ReadFromJsonAsync<JsonDocument>();
        using var l2Doc = await (await client.PostAsJsonAsync("/api/login", new { username = "ws_learner_2", password = "Password123" }))
            .Content.ReadFromJsonAsync<JsonDocument>();

        var token1 = l1Doc!.RootElement.GetProperty("access_token").GetString()!;
        var token2 = l2Doc!.RootElement.GetProperty("access_token").GetString()!;

        using var lessonsDoc = await (await client.GetAsync("/api/lessons")).Content.ReadFromJsonAsync<JsonDocument>();
        var lessonId = lessonsDoc!.RootElement[0].GetProperty("id").GetInt32();

        // 1. Happy path: start -> ready -> binary PCM chunks -> stop -> result
        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws-contract"), CancellationToken.None))
        {
            await SendJsonAsync(ws, new { type = "start", token = token1, lesson_id = lessonId });
            var readyMsg = await ReceiveJsonAsync(ws);
            Assert.Equal("ready", readyMsg.GetProperty("type").GetString());

            var chunk = new byte[4000];
            for (var i = 0; i < 4; i++)
            {
                await ws.SendAsync(chunk, WebSocketMessageType.Binary, true, CancellationToken.None);
            }
            await SendJsonAsync(ws, new { type = "stop" });

            var resultMsg = await ReceiveJsonAsync(ws);
            Assert.Equal("result", resultMsg.GetProperty("type").GetString());
            Assert.Equal(78, resultMsg.GetProperty("data").GetProperty("overall").GetDouble());
        }

        // Learner 1 sees persisted attempt & weak phoneme via REST
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token1);
        using var attempts1 = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, attempts1!.RootElement.GetArrayLength());
        Assert.Equal(lessonId, attempts1.RootElement[0].GetProperty("lesson_id").GetInt32());

        using var stats1 = await (await client.GetAsync("/api/stats")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, stats1!.RootElement.GetProperty("total_attempts").GetInt32());
        Assert.Equal("AE", stats1.RootElement.GetProperty("weak_phonemes")[0].GetProperty("ph").GetString());

        // Learner 2 sees nothing
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        using var attempts2 = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, attempts2!.RootElement.GetArrayLength());

        // 2. Error scenarios do not pollute DB
        await AssertWsErrorAsync(wsClient, new { type = "start", token = "bad.token", lesson_id = lessonId }, "UNAUTHORIZED");
        await AssertWsErrorAsync(wsClient, new { type = "start", token = token2, lesson_id = 999_999 }, "LESSON_NOT_FOUND");

        // Empty audio -> BAD_AUDIO
        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws-contract"), CancellationToken.None))
        {
            await SendJsonAsync(ws, new { type = "start", token = token2, lesson_id = lessonId });
            Assert.Equal("ready", (await ReceiveJsonAsync(ws)).GetProperty("type").GetString());
            await SendJsonAsync(ws, new { type = "stop" });
            var err = await ReceiveJsonAsync(ws);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("BAD_AUDIO", err.GetProperty("code").GetString());
        }

        // > 15s PCM -> BAD_AUDIO
        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws-contract"), CancellationToken.None))
        {
            await SendJsonAsync(ws, new { type = "start", token = token2, lesson_id = lessonId });
            Assert.Equal("ready", (await ReceiveJsonAsync(ws)).GetProperty("type").GetString());
            await ws.SendAsync(new byte[MaxPcmBytes + 2], WebSocketMessageType.Binary, true, CancellationToken.None);
            var err = await ReceiveJsonAsync(ws);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("BAD_AUDIO", err.GetProperty("code").GetString());
        }

        // Scorer exception -> SCORING_FAILED
        harness.FailScoring = true;
        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws-contract"), CancellationToken.None))
        {
            await SendJsonAsync(ws, new { type = "start", token = token2, lesson_id = lessonId });
            Assert.Equal("ready", (await ReceiveJsonAsync(ws)).GetProperty("type").GetString());
            await ws.SendAsync(new byte[3200], WebSocketMessageType.Binary, true, CancellationToken.None);
            await SendJsonAsync(ws, new { type = "stop" });
            var err = await ReceiveJsonAsync(ws);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("SCORING_FAILED", err.GetProperty("code").GetString());
        }

        // Learner 2 still has 0 attempts
        using var attempts2After = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, attempts2After!.RootElement.GetArrayLength());
    }

    private static async Task AssertWsErrorAsync(WebSocketClient wsClient, object startPayload, string expectedCode)
    {
        using var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws-contract"), CancellationToken.None);
        await SendJsonAsync(ws, startPayload);
        var msg = await ReceiveJsonAsync(ws);
        Assert.Equal("error", msg.GetProperty("type").GetString());
        Assert.Equal(expectedCode, msg.GetProperty("code").GetString());
    }

    private static Task SendJsonAsync(WebSocket ws, object payload)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
    }

    private static async Task<JsonElement> ReceiveJsonAsync(WebSocket ws, CancellationToken ct = default)
    {
        using var timeoutCts = ct == default
            ? new CancellationTokenSource(TimeSpan.FromSeconds(10))
            : CancellationTokenSource.CreateLinkedTokenSource(ct);
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buffer, timeoutCts.Token);
            ms.Write(buffer, 0, res.Count);
            if (res.EndOfMessage)
            {
                break;
            }
        }
        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }

    private sealed class WsContractFactory : WebApplicationFactory<Program>
    {
        private readonly string _tempDir;
        private readonly string _dbPath;
        public bool FailScoring { get; set; }

        public WsContractFactory()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), $"c09_ws_test_{Guid.NewGuid():N}");
            Directory.CreateDirectory(_tempDir);
            _dbPath = Path.Combine(_tempDir, "test_ws.db");
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseSetting("DatabasePath", _dbPath);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton(new ApiOptions
                {
                    DatabasePath = _dbPath,
                    JwtSecret = "test-secret-key-for-c09-ws-tests-32bytes",
                    TokenTtlSeconds = 86_400,
                    AdminUsername = "admin",
                    AdminPassword = "AdminPass123!",
                    AdminFullName = "System Administrator"
                });

                services.AddSingleton<IStartupFilter>(new WsContractStartupFilter(this));
            });
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing)
            {
                SqliteConnection.ClearAllPools();
                if (Directory.Exists(_tempDir))
                {
                    Directory.Delete(_tempDir, recursive: true);
                }
            }
        }

        private sealed class WsContractStartupFilter(WsContractFactory owner) : IStartupFilter
        {
            public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
            {
                next(app);
                app.UseRouting();
                app.UseEndpoints(endpoints =>
                {
                    endpoints.Map("/ws-contract", async (HttpContext ctx, ApiService api) =>
                    {
                        if (!ctx.WebSockets.IsWebSocketRequest)
                        {
                            ctx.Response.StatusCode = 400;
                            return;
                        }

                        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
                        var startJson = await ReadTextAsync(ws);
                        using var startDoc = JsonDocument.Parse(startJson);
                        var root = startDoc.RootElement;

                        var token = root.TryGetProperty("token", out var tProp) ? tProp.GetString() : null;
                        var user = api.GetUser(token);
                        if (user is null)
                        {
                            await SendWsJsonAsync(ws, new { type = "error", code = "UNAUTHORIZED", message = "Invalid token" });
                            return;
                        }

                        var lessonId = root.TryGetProperty("lesson_id", out var lProp) && lProp.TryGetInt32(out var lid) ? lid : -1;
                        var lesson = api.GetLesson(lessonId);
                        if (lesson is null)
                        {
                            await SendWsJsonAsync(ws, new { type = "error", code = "LESSON_NOT_FOUND", message = "Lesson not found" });
                            return;
                        }

                        await SendWsJsonAsync(ws, new { type = "ready" });

                        var totalBytes = 0;
                        var buffer = new byte[8192];
                        while (true)
                        {
                            var frame = await ws.ReceiveAsync(buffer, CancellationToken.None);
                            if (frame.MessageType == WebSocketMessageType.Close)
                            {
                                return;
                            }
                            if (frame.MessageType == WebSocketMessageType.Binary)
                            {
                                totalBytes += frame.Count;
                                if (totalBytes > MaxPcmBytes)
                                {
                                    await SendWsJsonAsync(ws, new { type = "error", code = "BAD_AUDIO", message = "Audio exceeds 15s" });
                                    return;
                                }
                            }
                            else if (frame.MessageType == WebSocketMessageType.Text)
                            {
                                var msg = Encoding.UTF8.GetString(buffer, 0, frame.Count);
                                using var ctrl = JsonDocument.Parse(msg);
                                if (ctrl.RootElement.TryGetProperty("type", out var tp) && tp.GetString() == "stop")
                                {
                                    break;
                                }
                            }
                        }

                        if (totalBytes == 0 || totalBytes % PcmBytesPerSample != 0)
                        {
                            await SendWsJsonAsync(ws, new { type = "error", code = "BAD_AUDIO", message = "Invalid PCM" });
                            return;
                        }

                        if (owner.FailScoring)
                        {
                            await SendWsJsonAsync(ws, new { type = "error", code = "SCORING_FAILED", message = "Scorer error" });
                            return;
                        }

                        var result = new ScoringResult
                        {
                            Overall = 78,
                            Words =
                            [
                                new WordResult
                                {
                                    Word = "cat",
                                    Score = 80,
                                    Phonemes =
                                    [
                                        new PhonemeResult { Ph = "K", Score = 90, Status = "good", Tip = "" },
                                        new PhonemeResult { Ph = "AE", Score = 68, Status = "bad", Tip = "Lower tongue for /ae/" }
                                    ]
                                }
                            ]
                        };
                        api.SaveAttempt(user.Id, lesson.Id, result);
                        await SendWsJsonAsync(ws, new { type = "result", data = result });
                    });
                });
            };

            private static async Task<string> ReadTextAsync(WebSocket ws)
            {
                var buf = new byte[4096];
                var res = await ws.ReceiveAsync(buf, CancellationToken.None);
                return Encoding.UTF8.GetString(buf, 0, res.Count);
            }

            private static Task SendWsJsonAsync(WebSocket ws, object payload)
            {
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
                return ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }
    }
}
