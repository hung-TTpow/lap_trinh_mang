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

app.Map("/ws", async (HttpContext context) =>
{
    // (A) Chỉ nhận yêu cầu WebSocket
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }
    using var socket = await context.WebSockets.AcceptWebSocketAsync();

    // (B) Chờ nhận tin đầu tiên
    var buffer = new byte[4096];
    var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);

    // (C) Đọc JSON và kiểm tra
    var reply = "{\"type\":\"error\",\"code\":\"UNAUTHORIZED\"}";
    try
    {
        using var doc = JsonDocument.Parse(buffer.AsMemory(0, received.Count));
        var root = doc.RootElement;

        if (root.GetProperty("type").GetString() == "start" &&
            root.GetProperty("token").GetString() == "demo")
        {
            reply = root.GetProperty("lesson_id").GetInt32() == 1
                ? "{\"type\":\"ready\"}"
                : "{\"type\":\"error\",\"code\":\"LESSON_NOT_FOUND\"}";
        }
    }
    catch (Exception)
    {
        // Tin sai định dạng: giữ nguyên câu trả lời lỗi
    }

    // (D) Gửi trả lời cho tin start
    await socket.SendAsync(Encoding.UTF8.GetBytes(reply), WebSocketMessageType.Text, true, CancellationToken.None);

    // (E) Nhận âm thanh cho đến khi có tin stop
    if (reply == "{\"type\":\"ready\"}")
    {
        const int minBytes = 8000;    // 0,25 giây (16000 mẫu/giây x 2 byte)
        const int maxBytes = 480000;  // 15 giây
        using var audio = new MemoryStream();
        var stopped = false;

        while (!stopped && audio.Length <= maxBytes)
        {
            var part = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), CancellationToken.None);

            if (part.MessageType == WebSocketMessageType.Close) return;

            if (part.MessageType == WebSocketMessageType.Binary)
                audio.Write(buffer, 0, part.Count);
            else
                stopped = Encoding.UTF8.GetString(buffer, 0, part.Count).Contains("\"stop\"");
        }

        // (F) Kiểm tra độ dài, lưu WAV tạm rồi chấm điểm
        var answer = "{\"type\":\"error\",\"code\":\"BAD_AUDIO\"}";
        if (audio.Length >= minBytes && audio.Length <= maxBytes && audio.Length % 2 == 0)
        {
            var wavPath = Path.Combine(Path.GetTempPath(), $"c09-{Guid.NewGuid():N}.wav");
            try
            {
                SaveWav(wavPath, audio.ToArray());

                var scorer = context.RequestServices.GetRequiredService<IPronunciationScorer>();
                const string text = "The cat sat on the mat."; // tạm thời, sau lấy từ bài luyện

                // Chấm ở luồng riêng để không chặn server
                var result = await Task.Run(() => scorer.Score(wavPath, text));
                answer = JsonSerializer.Serialize(new { type = "result", data = result });
            }
            catch (ScoringException ex)
            {
                answer = JsonSerializer.Serialize(new { type = "error", code = ex.Code, message = ex.Message });
            }
            catch (Exception ex)
            {
                app.Logger.LogError(ex, "Lỗi khi chấm điểm");
                answer = "{\"type\":\"error\",\"code\":\"SCORING_FAILED\"}";
            }
            finally
            {
                File.Delete(wavPath);
            }
        }

        await socket.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "xong", CancellationToken.None);
});

app.Run();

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