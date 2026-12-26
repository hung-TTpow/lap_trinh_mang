using System.Net.WebSockets;
using System.Text;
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

public partial class Program { }
