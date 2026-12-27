using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using C09.Server.Api;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddC09Api(builder.Configuration);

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
        const int minBytes = 6400;    // 0,2 giây (16000 mẫu/giây x 2 byte)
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

        // (F) Kiểm tra độ dài rồi trả lời (tạm thời chưa chấm điểm)
        var answer = audio.Length < minBytes || audio.Length > maxBytes || audio.Length % 2 != 0
            ? "{\"type\":\"error\",\"code\":\"BAD_AUDIO\"}"
            : $"{{\"type\":\"result\",\"data\":{{\"bytes\":{audio.Length}}}}}";

        await socket.SendAsync(Encoding.UTF8.GetBytes(answer), WebSocketMessageType.Text, true, CancellationToken.None);
    }

    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "xong", CancellationToken.None);
});

app.Run();

public partial class Program { }