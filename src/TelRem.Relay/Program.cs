using System.Security.Cryptography;
using Microsoft.AspNetCore.HttpOverrides;
using System.Text;
using TelRem.Relay;
using TelRem.Shared;

// TelRem-Relay: der einzige öffentlich erreichbare Punkt. Der Controller (hinter NAT, ohne Portfreigabe)
// verbindet sich ausgehend hierher; Clients und Browser sprechen das Relay an, als wäre es der Controller.

var builder = WebApplication.CreateBuilder(args);

var key = builder.Configuration["Relay:Key"] ?? "";
if (key.Length < 32)
    throw new InvalidOperationException("Relay:Key muss gesetzt und mindestens 32 Zeichen lang sein (derselbe Wert wie beim Controller).");
var keyBytes = Encoding.UTF8.GetBytes(key);

builder.Services.AddSingleton<TunnelHub>();

// Steht ein TLS-Proxy (z. B. Caddy) vor dem Relay, kennt nur dieser die echte Client-Adresse. Seinen
// X-Forwarded-For-Angaben darf man nur trauen, wenn das Relay selbst nicht direkt aus dem Internet erreichbar ist.
var trustProxy = builder.Configuration.GetValue<bool>("Relay:TrustForwardedHeaders");
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = RelayProtocol.MaxBodyBytes);

var app = builder.Build();
if (trustProxy) app.UseForwardedHeaders();
app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(20) });

app.MapGet(RelayProtocol.HealthPath, (TunnelHub hub) => Results.Ok(new { status = "ok", controllerConnected = hub.IsConnected }));

app.Map(RelayProtocol.TunnelPath, async (HttpContext ctx, TunnelHub hub) =>
{
    if (!ctx.WebSockets.IsWebSocketRequest)
    {
        ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var presented = Encoding.UTF8.GetBytes(ctx.Request.Headers[RelayProtocol.KeyHeader].ToString());
    if (!CryptographicOperations.FixedTimeEquals(presented, keyBytes))
    {
        app.Logger.LogWarning("Tunnel-Anmeldung mit falschem Schlüssel von {Address} abgelehnt.", ctx.Connection.RemoteIpAddress);
        ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
        return;
    }

    using var socket = await ctx.WebSockets.AcceptWebSocketAsync();
    await hub.RunAsync(socket, ctx.RequestAborted);
});

// Alles andere geht durch den Tunnel zum Controller. Bewusst eine Catch-all-Route und nicht MapFallback:
// dessen Muster lässt Pfade mit Dateiendung (z. B. /admin/admin.css) aus.
app.Map("/{**path}", (HttpContext ctx, TunnelHub hub) => hub.ProxyAsync(ctx));

app.Run();
