using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using C09.Server.Scoring;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace C09.Tests;

public sealed class WebSocketIntegrationTests
{
    private const int PcmSampleRate = 16_000;
    private const int PcmBytesPerSample = 2;
    private const int MaxSeconds = 15;
    private const int MaxPcmBytes = PcmSampleRate * PcmBytesPerSample * MaxSeconds;

    [Fact]
    public async Task RealWsEndpoint_AuthenticatesScoresPersistsAndIsolatesHistory()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var wsClient = factory.Server.CreateWebSocketClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await client.PostAsJsonAsync("/api/register", new { username = "ws_learner_1", password = "Password123" });
        await client.PostAsJsonAsync("/api/register", new { username = "ws_learner_2", password = "Password123" });

        var token1 = await LoginTokenAsync(client, "ws_learner_1", "Password123");
        var token2 = await LoginTokenAsync(client, "ws_learner_2", "Password123");

        using var lessonsDoc = await (await client.GetAsync("/api/lessons")).Content.ReadFromJsonAsync<JsonDocument>();
        var targetLesson = lessonsDoc!.RootElement[2];
        var lessonId = targetLesson.GetProperty("id").GetInt32();
        var expectedWord = targetLesson.GetProperty("text").GetString()!.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];

        var beforeTempCount = Directory.GetFiles(Path.GetTempPath(), "c09-*.wav").Length;

        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(ws, new { type = "start", token = token1, lesson_id = lessonId }, cts.Token);
            var readyMsg = await ReceiveJsonAsync(ws, cts.Token);
            Assert.Equal("ready", readyMsg.GetProperty("type").GetString());

            var pcmBytes = BuildSinePcmBytes(durationSeconds: 1.0);
            for (var offset = 0; offset < pcmBytes.Length; offset += 3200)
            {
                var count = Math.Min(3200, pcmBytes.Length - offset);
                await ws.SendAsync(new ArraySegment<byte>(pcmBytes, offset, count), WebSocketMessageType.Binary, true, cts.Token);
            }
            await SendJsonAsync(ws, new { type = "stop" }, cts.Token);

            var resultMsg = await ReceiveJsonAsync(ws, cts.Token);
            Assert.Equal("result", resultMsg.GetProperty("type").GetString());
            var data = resultMsg.GetProperty("data");
            Assert.InRange(data.GetProperty("overall").GetInt32(), 0, 100);
            Assert.Equal(expectedWord.ToLowerInvariant(), data.GetProperty("words")[0].GetProperty("word").GetString()!.ToLowerInvariant());
        }

        var afterTempCount = Directory.GetFiles(Path.GetTempPath(), "c09-*.wav").Length;
        Assert.Equal(beforeTempCount, afterTempCount);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token1);
        using var attempts1 = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, attempts1!.RootElement.GetArrayLength());
        Assert.Equal(lessonId, attempts1.RootElement[0].GetProperty("lesson_id").GetInt32());
        Assert.Equal(targetLesson.GetProperty("text").GetString(), attempts1.RootElement[0].GetProperty("lesson_text").GetString());

        using var stats1 = await (await client.GetAsync("/api/stats")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(1, stats1!.RootElement.GetProperty("total_attempts").GetInt32());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token2);
        using var attempts2 = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, attempts2!.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task RealWsEndpoint_EnforcesErrorCodes_WithoutPollutingDatabase()
    {
        using var factory = new TestServerFactory();
        using var client = factory.CreateClient();
        var wsClient = factory.Server.CreateWebSocketClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await client.PostAsJsonAsync("/api/register", new { username = "ws_err_user", password = "Password123" });
        var token = await LoginTokenAsync(client, "ws_err_user", "Password123");

        // 1. UNAUTHORIZED (invalid token, legacy demo token, malformed JSON)
        await AssertStartErrorAsync(wsClient, new { type = "start", token = "bad.token", lesson_id = 1 }, "UNAUTHORIZED", cts.Token);
        await AssertStartErrorAsync(wsClient, new { type = "start", token = "demo", lesson_id = 1 }, "UNAUTHORIZED", cts.Token);

        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await ws.SendAsync(Encoding.UTF8.GetBytes("{not-json"), WebSocketMessageType.Text, true, cts.Token);
            var err = await ReceiveJsonAsync(ws, cts.Token);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("UNAUTHORIZED", err.GetProperty("code").GetString());
        }

        // 2. LESSON_NOT_FOUND
        await AssertStartErrorAsync(wsClient, new { type = "start", token, lesson_id = 999_999 }, "LESSON_NOT_FOUND", cts.Token);

        // 3. BAD_AUDIO (< minBytes, odd bytes, silence, > 15s)
        await AssertBadAudioAsync(wsClient, token, new byte[100], sendStop: true, cts.Token);
        await AssertBadAudioAsync(wsClient, token, new byte[16_001], sendStop: true, cts.Token);
        await AssertBadAudioAsync(wsClient, token, new byte[16_000], sendStop: true, cts.Token);
        await AssertBadAudioAsync(wsClient, token, new byte[MaxPcmBytes + 2], sendStop: false, cts.Token);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var attempts = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, attempts!.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task RealWsEndpoint_ReturnsScoringFailed_WhenScorerThrows_AndDoesNotSave()
    {
        using var factory = new TestServerFactory(services =>
        {
            services.RemoveAll<IPronunciationScorer>();
            services.AddSingleton<IPronunciationScorer>(new ThrowingScorer());
        });
        using var client = factory.CreateClient();
        var wsClient = factory.Server.CreateWebSocketClient();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await client.PostAsJsonAsync("/api/register", new { username = "ws_fail_user", password = "Password123" });
        var token = await LoginTokenAsync(client, "ws_fail_user", "Password123");
        var beforeTempCount = Directory.GetFiles(Path.GetTempPath(), "c09-*.wav").Length;

        using (var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), cts.Token))
        {
            await SendJsonAsync(ws, new { type = "start", token, lesson_id = 1 }, cts.Token);
            Assert.Equal("ready", (await ReceiveJsonAsync(ws, cts.Token)).GetProperty("type").GetString());
            await ws.SendAsync(BuildSinePcmBytes(0.5), WebSocketMessageType.Binary, true, cts.Token);
            await SendJsonAsync(ws, new { type = "stop" }, cts.Token);

            var err = await ReceiveJsonAsync(ws, cts.Token);
            Assert.Equal("error", err.GetProperty("type").GetString());
            Assert.Equal("SCORING_FAILED", err.GetProperty("code").GetString());
        }

        Assert.Equal(beforeTempCount, Directory.GetFiles(Path.GetTempPath(), "c09-*.wav").Length);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var attempts = await (await client.GetAsync("/api/attempts")).Content.ReadFromJsonAsync<JsonDocument>();
        Assert.Equal(0, attempts!.RootElement.GetArrayLength());
    }

    private static async Task<string> LoginTokenAsync(HttpClient client, string username, string password)
    {
        using var doc = await (await client.PostAsJsonAsync("/api/login", new { username, password }))
            .Content.ReadFromJsonAsync<JsonDocument>();
        return doc!.RootElement.GetProperty("access_token").GetString()!;
    }

    private static async Task AssertBadAudioAsync(
        WebSocketClient wsClient,
        string token,
        byte[] pcmPayload,
        bool sendStop,
        CancellationToken ct)
    {
        using var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), ct);
        await SendJsonAsync(ws, new { type = "start", token, lesson_id = 1 }, ct);
        Assert.Equal("ready", (await ReceiveJsonAsync(ws, ct)).GetProperty("type").GetString());
        await ws.SendAsync(pcmPayload, WebSocketMessageType.Binary, true, ct);
        if (sendStop)
        {
            await SendJsonAsync(ws, new { type = "stop" }, ct);
        }
        var err = await ReceiveJsonAsync(ws, ct);
        Assert.Equal("error", err.GetProperty("type").GetString());
        Assert.Equal("BAD_AUDIO", err.GetProperty("code").GetString());
    }

    private static byte[] BuildSinePcmBytes(double durationSeconds)
    {
        var sampleCount = (int)(PcmSampleRate * durationSeconds);
        var bytes = new byte[sampleCount * PcmBytesPerSample];
        for (var i = 0; i < sampleCount; i++)
        {
            var sample = (short)(8000 * Math.Sin(2 * Math.PI * 440 * i / PcmSampleRate));
            BitConverter.TryWriteBytes(bytes.AsSpan(i * 2, 2), sample);
        }
        return bytes;
    }

    private static async Task AssertStartErrorAsync(
        WebSocketClient wsClient,
        object startPayload,
        string expectedCode,
        CancellationToken ct)
    {
        using var ws = await wsClient.ConnectAsync(new Uri("ws://localhost/ws"), ct);
        await SendJsonAsync(ws, startPayload, ct);
        var msg = await ReceiveJsonAsync(ws, ct);
        Assert.Equal("error", msg.GetProperty("type").GetString());
        Assert.Equal(expectedCode, msg.GetProperty("code").GetString());
    }

    private static Task SendJsonAsync(WebSocket ws, object payload, CancellationToken ct)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        return ws.SendAsync(bytes, WebSocketMessageType.Text, true, ct);
    }

    private static async Task<JsonElement> ReceiveJsonAsync(WebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[4096];
        using var ms = new MemoryStream();
        while (true)
        {
            var res = await ws.ReceiveAsync(buffer, ct);
            ms.Write(buffer, 0, res.Count);
            if (res.EndOfMessage)
            {
                break;
            }
        }
        using var doc = JsonDocument.Parse(ms.ToArray());
        return doc.RootElement.Clone();
    }

    private sealed class ThrowingScorer : IPronunciationScorer
    {
        public bool IsModelLoaded => false;
        public ScoringResult Score(string wavPath, string text) => throw new InvalidOperationException("Simulated scorer failure");
        public string ScoreToJson(string wavPath, string text) => throw new InvalidOperationException("Simulated scorer failure");
        public void Dispose() { }
    }
}
