using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;

if (args is ["--generate-token"])
{
    Console.WriteLine(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_'));
    return;
}

var token = Environment.GetEnvironmentVariable("SEFIRAH_RELAY_TOKEN");
if (token is not { Length: 43 } || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
    throw new InvalidOperationException("Set SEFIRAH_RELAY_TOKEN to a token created with --generate-token.");

var expected = Encoding.ASCII.GetBytes("Bearer " + token);
var builder = WebApplication.CreateBuilder(args);
if (string.IsNullOrEmpty(builder.Configuration["urls"]))
    builder.WebHost.UseUrls(Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port
        ? $"http://0.0.0.0:{port}"
        : "http://127.0.0.1:8787");

var app = builder.Build();
var room = new RelayRoom();
// Often enough for proxies and mobile carriers to keep an idle connection, rarely enough to let the phone's radio sleep.
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(45),
    KeepAliveTimeout = TimeSpan.FromSeconds(20)
});
app.MapGet("/healthz", () => Results.Ok());
app.Map("/sefirah/{role}", async (HttpContext context, string role) =>
{
    if (role is not ("desktop" or "phone"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    var presented = context.Request.Headers.Authorization.ToString();
    if (presented.Length != expected.Length ||
        !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), expected))
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    await room.JoinAsync(role == "desktop", socket, context.RequestAborted);
});

await app.RunAsync();
