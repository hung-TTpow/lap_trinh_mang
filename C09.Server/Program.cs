using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using C09.Server.Api;
using C09.Server.Scoring;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddC09Api(builder.Configuration);
builder.Services.AddSingleton<IPronunciationScorer>(_ => new PronunciationScorer(new ScoringOptions
{
    // Khi chạy thử mà chưa có model .onnx thì dùng điểm mô phỏng
    AllowFallbackWithoutModel = builder.Environment.IsDevelopment()
}));

var app = builder.Build();

app.InitializeC09Database();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();
app.MapC09ApiEndpoints();

app.Map("/ws", (HttpContext context) => HandleWebSocketAsync(context, app.Logger));

app.Run();

static async Task HandleWebSocketAsync(HttpContext context, ILogger logger)
{
    // (A) Chỉ nhận yêu cầu WebSocket
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var api = context.RequestServices.GetRequiredService<ApiService>();
    var scorer = context.RequestServices.GetRequiredService<IPronunciationScorer>();

    try
    {
        // (B) Chờ nhận tin start (text JSON, giới hạn 15s chờ handshake)
        using var startCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        startCts.CancelAfter(TimeSpan.FromSeconds(15));
        var (startClosed, startTooLarge, startText) = await ReceiveTextMessageAsync(socket, startCts.Token);
        if (startClosed)
        {
            await CloseSafelyAsync(socket);
            return;
        }
        if (startTooLarge || startText is null)
        {
            await SendTextAsync(socket, BuildWsError("UNAUTHORIZED", "Invalid start handshake"), context.RequestAborted);
            await CloseSafelyAsync(socket);
            return;
        }

        // (C) Xác thực token qua ApiService.GetUser và kiểm tra bài luyện qua ApiService.GetLesson
        var (user, lesson, errorJson) = ValidateStartHandshake(startText, api);
        if (errorJson is not null || user is null || lesson is null)
        {
            await SendTextAsync(socket, errorJson ?? BuildWsError("UNAUTHORIZED", "Invalid start handshake"), context.RequestAborted);
            await CloseSafelyAsync(socket);
            return;
        }

        // (D) Báo sẵn sàng nhận luồng âm thanh
        await SendTextAsync(socket, """{"type":"ready"}""", context.RequestAborted);

        // (E) Nhận âm thanh PCM 16-bit 16 kHz mono cho đến khi có tin stop (tối đa 30s cho phiên thu)
        const int minBytes = 8000;    // 0,25 giây (16000 mẫu/giây x 2 byte)
        const int maxBytes = 480000;  // 15 giây
        using var audioCts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        audioCts.CancelAfter(TimeSpan.FromSeconds(30));
        var (disconnected, controlTooLarge, pcmBytes) = await ReceivePcmUntilStopAsync(socket, maxBytes, audioCts.Token);
        if (disconnected)
        {
            await CloseSafelyAsync(socket);
            return;
        }

        // (F) Kiểm tra độ dài, lưu WAV tạm, chấm điểm, lưu lịch sử vào SQLite rồi xóa WAV tạm
        var answer = BuildWsError("BAD_AUDIO", "Audio must be 0.25s - 15s of 16-bit PCM");
        if (!controlTooLarge && pcmBytes.Length >= minBytes && pcmBytes.Length <= maxBytes && pcmBytes.Length % 2 == 0)
        {
            var wavPath = Path.Combine(Path.GetTempPath(), $"c09-{Guid.NewGuid():N}.wav");
            try
            {
                SaveWav(wavPath, pcmBytes);

                // Chấm ở luồng riêng để không chặn server
                var result = await Task.Run(() => scorer.Score(wavPath, lesson.Text));
                api.SaveAttempt(user.Id, lesson.Id, result);
                answer = JsonSerializer.Serialize(new { type = "result", data = result });
            }
            catch (ScoringException ex)
            {
                if (ex.Code == ScoringErrorCodes.BadAudio)
                {
                    answer = BuildWsError(ScoringErrorCodes.BadAudio, "Invalid or unclear audio");
                }
                else
                {
                    logger.LogError(ex, "Lỗi module chấm điểm");
                    answer = BuildWsError(ScoringErrorCodes.ScoringFailed, "Scoring failed");
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Lỗi khi chấm điểm hoặc lưu kết quả");
                answer = BuildWsError(ScoringErrorCodes.ScoringFailed, "Scoring or saving attempt failed");
            }
            finally
            {
                try
                {
                    if (File.Exists(wavPath))
                    {
                        File.Delete(wavPath);
                    }
                }
                catch (IOException)
                {
                    // Tránh lỗi dọn tệp tạm làm gián đoạn phản hồi tới client
                }
            }
        }

        await SendTextAsync(socket, answer, context.RequestAborted);
        await CloseSafelyAsync(socket);
    }
    catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
    {
        // Client ngắt kết nối hoặc quá thời gian chờ
        await CloseSafelyAsync(socket);
    }
}

static (UserPublic? User, LessonOut? Lesson, string? ErrorJson) ValidateStartHandshake(
    string startText,
    ApiService api)
{
    try
    {
        using var doc = JsonDocument.Parse(startText);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (null, null, BuildWsError("UNAUTHORIZED", "Invalid start payload"));
        }

        if (!root.TryGetProperty("type", out var typeProp) ||
            typeProp.ValueKind != JsonValueKind.String ||
            typeProp.GetString() != "start")
        {
            return (null, null, BuildWsError("UNAUTHORIZED", "Expected start handshake"));
        }

        var token = root.TryGetProperty("token", out var tokenProp) && tokenProp.ValueKind == JsonValueKind.String
            ? tokenProp.GetString()
            : null;
        var user = api.GetUser(token);
        if (user is null)
        {
            return (null, null, BuildWsError("UNAUTHORIZED", "Invalid or expired token"));
        }

        var lessonId = root.TryGetProperty("lesson_id", out var lessonProp) &&
                       lessonProp.ValueKind == JsonValueKind.Number &&
                       lessonProp.TryGetInt32(out var parsedLessonId)
            ? parsedLessonId
            : -1;
        var lesson = api.GetLesson(lessonId);
        if (lesson is null)
        {
            return (user, null, BuildWsError("LESSON_NOT_FOUND", "Lesson not found"));
        }

        return (user, lesson, null);
    }
    catch (JsonException)
    {
        return (null, null, BuildWsError("UNAUTHORIZED", "Malformed start JSON"));
    }
}

static async Task<(bool Closed, bool TooLarge, string? Text)> ReceiveTextMessageAsync(
    WebSocket socket,
    CancellationToken ct)
{
    const int maxControlBytes = 16_384;
    var buffer = new byte[4096];
    using var ms = new MemoryStream();
    while (true)
    {
        var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        if (part.MessageType == WebSocketMessageType.Close)
        {
            return (true, false, null);
        }
        if (part.MessageType != WebSocketMessageType.Text)
        {
            return (false, false, null);
        }
        if (ms.Length + part.Count > maxControlBytes)
        {
            return (false, true, null);
        }
        ms.Write(buffer, 0, part.Count);
        if (part.EndOfMessage)
        {
            return (false, false, Encoding.UTF8.GetString(ms.ToArray()));
        }
    }
}

static async Task<(bool Disconnected, bool ControlTooLarge, byte[] PcmBytes)> ReceivePcmUntilStopAsync(
    WebSocket socket,
    int maxBytes,
    CancellationToken ct)
{
    const int maxControlBytes = 16_384;
    var buffer = new byte[4096];
    using var audio = new MemoryStream();
    using var textBuffer = new MemoryStream();
    var stopped = false;

    while (!stopped && audio.Length <= maxBytes)
    {
        var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct);
        if (part.MessageType == WebSocketMessageType.Close)
        {
            return (true, false, Array.Empty<byte>());
        }

        if (part.MessageType == WebSocketMessageType.Binary)
        {
            audio.Write(buffer, 0, part.Count);
        }
        else if (part.MessageType == WebSocketMessageType.Text)
        {
            if (textBuffer.Length + part.Count > maxControlBytes)
            {
                return (false, true, Array.Empty<byte>());
            }
            textBuffer.Write(buffer, 0, part.Count);
            if (part.EndOfMessage)
            {
                var ctrlText = Encoding.UTF8.GetString(textBuffer.ToArray());
                textBuffer.SetLength(0);
                stopped = IsStopControlMessage(ctrlText);
            }
        }
    }

    return (false, false, audio.ToArray());
}

static bool IsStopControlMessage(string message)
{
    try
    {
        using var doc = JsonDocument.Parse(message);
        return doc.RootElement.ValueKind == JsonValueKind.Object &&
               doc.RootElement.TryGetProperty("type", out var tp) &&
               tp.ValueKind == JsonValueKind.String &&
               tp.GetString() == "stop";
    }
    catch (JsonException)
    {
        return false;
    }
}

static string BuildWsError(string code, string message) =>
    JsonSerializer.Serialize(new { type = "error", code, message });

static Task SendTextAsync(WebSocket socket, string json, CancellationToken ct) =>
    socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct);

static async Task CloseSafelyAsync(WebSocket socket)
{
    try
    {
        if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
        {
            using var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "xong", closeCts.Token);
        }
    }
    catch (Exception ex) when (ex is WebSocketException or IOException or ObjectDisposedException or OperationCanceledException)
    {
        // Client closed connection before server close handshake completed
    }
}

// Ghi dữ liệu PCM 16-bit, 16 kHz, mono thành file WAV (44 byte header + dữ liệu)
static void SaveWav(string path, byte[] pcm)
{
    using var writer = new BinaryWriter(File.Create(path));
    writer.Write("RIFF"u8);
    writer.Write(36 + pcm.Length);
    writer.Write("WAVE"u8);
    writer.Write("fmt "u8);
    writer.Write(16);               // độ dài phần fmt
    writer.Write((short)1);         // PCM
    writer.Write((short)1);         // mono
    writer.Write(16000);            // tần số lấy mẫu
    writer.Write(16000 * 2);        // số byte mỗi giây
    writer.Write((short)2);         // số byte mỗi mẫu
    writer.Write((short)16);        // số bit mỗi mẫu
    writer.Write("data"u8);
    writer.Write(pcm.Length);
    writer.Write(pcm);
}

public partial class Program { }
