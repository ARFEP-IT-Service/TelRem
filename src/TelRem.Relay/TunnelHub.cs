using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using TelRem.Shared;

namespace TelRem.Relay;

/// <summary>
/// Hält die (eine) Tunnelverbindung des Controllers und reicht HTTP-Anfragen aus dem Internet hindurch.
/// </summary>
public sealed class TunnelHub(ILogger<TunnelHub> logger)
{
    private static readonly TimeSpan ResponseTimeout = TimeSpan.FromSeconds(30);

    // Gelten nur für eine einzelne Verbindung bzw. werden vom Relay selbst gesetzt
    private static readonly HashSet<string> NotForwarded = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer", "Content-Length",
        "X-Forwarded-For", "X-Forwarded-Proto", "X-Forwarded-Host", "Forwarded", RelayProtocol.KeyHeader,
    };

    private Tunnel? _tunnel;
    private long _nextId;

    public bool IsConnected => _tunnel is { Socket.State: WebSocketState.Open };

    /// <summary>Bedient die Tunnelverbindung, bis sie endet. Eine neue Verbindung löst die bisherige ab.</summary>
    public async Task RunAsync(WebSocket socket, CancellationToken ct)
    {
        var tunnel = new Tunnel(socket);
        Interlocked.Exchange(ref _tunnel, tunnel)?.Socket.Abort();
        logger.LogInformation("Controller verbunden.");
        try
        {
            while (await TunnelFrames.ReceiveAsync(socket, ct) is { } message)
            {
                if (JsonSerializer.Deserialize<TunnelResponse>(message) is { } response
                    && tunnel.Pending.TryRemove(response.Id, out var waiting))
                    waiting.TrySetResult(response);
            }
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // Verbindung abgebrochen – der Controller verbindet sich von selbst neu
        }
        finally
        {
            Interlocked.CompareExchange(ref _tunnel, null, tunnel);
            foreach (var waiting in tunnel.Pending.Values) waiting.TrySetCanceled();
            logger.LogWarning("Controller getrennt.");
        }
    }

    public async Task ProxyAsync(HttpContext ctx)
    {
        if (_tunnel is not { Socket.State: WebSocketState.Open } tunnel)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status502BadGateway, "Der Controller ist gerade nicht mit dem Relay verbunden.");
            return;
        }

        using var body = new MemoryStream();
        try
        {
            await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted);
        }
        catch (BadHttpRequestException)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status413PayloadTooLarge, "Anfrage zu groß.");
            return;
        }

        var headers = ctx.Request.Headers
            .Where(h => !NotForwarded.Contains(h.Key))
            .ToDictionary(h => h.Key, h => h.Value.ToArray()!, StringComparer.OrdinalIgnoreCase);
        // Das Relay ist der äußerste Punkt: Herkunft selbst eintragen statt Angaben des Aufrufers zu übernehmen
        headers["X-Forwarded-For"] = [ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown"];
        headers["X-Forwarded-Proto"] = [ctx.Request.Scheme];
        headers["X-Forwarded-Host"] = [ctx.Request.Host.Value ?? ""];

        var request = new TunnelRequest(Interlocked.Increment(ref _nextId), ctx.Request.Method,
            ctx.Request.Path + ctx.Request.QueryString, headers!, body.ToArray());
        var waiting = new TaskCompletionSource<TunnelResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        tunnel.Pending[request.Id] = waiting;

        TunnelResponse response;
        try
        {
            await tunnel.SendAsync(JsonSerializer.SerializeToUtf8Bytes(request), ctx.RequestAborted);
            response = await waiting.Task.WaitAsync(ResponseTimeout, ctx.RequestAborted);
        }
        catch (TimeoutException)
        {
            await WriteErrorAsync(ctx, StatusCodes.Status504GatewayTimeout, "Der Controller hat nicht rechtzeitig geantwortet.");
            return;
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            if (!ctx.RequestAborted.IsCancellationRequested)
                await WriteErrorAsync(ctx, StatusCodes.Status502BadGateway, "Die Verbindung zum Controller wurde unterbrochen.");
            return;
        }
        finally
        {
            tunnel.Pending.TryRemove(request.Id, out _);
        }

        ctx.Response.StatusCode = response.Status;
        foreach (var (name, values) in response.Headers)
            if (!NotForwarded.Contains(name))
                ctx.Response.Headers[name] = values;
        if (response.Body.Length > 0)
            await ctx.Response.Body.WriteAsync(response.Body, ctx.RequestAborted);
    }

    private static Task WriteErrorAsync(HttpContext ctx, int status, string message)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        return ctx.Response.WriteAsync(message);
    }

    private sealed class Tunnel(WebSocket socket)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public WebSocket Socket { get; } = socket;
        public ConcurrentDictionary<long, TaskCompletionSource<TunnelResponse>> Pending { get; } = new();

        public async Task SendAsync(byte[] message, CancellationToken ct)
        {
            await _sendLock.WaitAsync(ct);
            try { await TunnelFrames.SendAsync(Socket, message, ct); }
            finally { _sendLock.Release(); }
        }
    }
}
