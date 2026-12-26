using System.Net.WebSockets;
using System.Text;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseWebSockets();

app.Map("/ws", async (HttpContext context) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = 400;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    var message = Encoding.UTF8.GetBytes("{\"type\":\"ready\"}");
    await socket.SendAsync(message, WebSocketMessageType.Text, true, CancellationToken.None);
    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "xong", CancellationToken.None);
});

app.Run();