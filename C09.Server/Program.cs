var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.MapGet("/", () => "C09 server dang chay");

app.Run();