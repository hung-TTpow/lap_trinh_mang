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

    // (D) Gửi trả lời rồi đóng kết nối
    await socket.SendAsync(Encoding.UTF8.GetBytes(reply), WebSocketMessageType.Text, true, CancellationToken.None);
    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "xong", CancellationToken.None);
});

app.Run();

public partial class Program { }