using System.Net.WebSockets;
using System.Text.Json;
using TelRem.Shared;

namespace TelRem.Controller.Services;

public sealed class RelayOptions
{
    /// <summary>Adresse des Relays, z. B. https://telefon.example.com. Leer = kein Relay.</summary>
    public string? Url { get; set; }
    /// <summary>Gemeinsamer Schlüssel von Relay und Controller (mindestens 32 Zeichen).</summary>
    public string? Key { get; set; }
    /// <summary>Wohin der Agent die Anfragen lokal weitergibt; Standard: die eigene Adresse aus "Urls".</summary>
    public string? LocalUrl { get; set; }
}

/// <summary>
/// Macht den Controller ohne Portfreigabe erreichbar: baut eine ausgehende WebSocket-Verbindung zum Relay
/// auf und beantwortet darüber die HTTP-Anfragen, die das Relay aus dem Internet entgegennimmt.
/// </summary>
public sealed class RelayAgent(RelayOptions options, IConfiguration config, ILogger<RelayAgent> logger) : BackgroundService
{
    // Diese Header gelten nur für eine einzelne Verbindung und dürfen nicht durchgereicht werden
    private static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Transfer-Encoding", "Upgrade", "Proxy-Connection", "TE", "Trailer", "Host", "Content-Length",
    };

    private readonly HttpClient _local = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        if (string.IsNullOrWhiteSpace(options.Url)) return;
        if (options.Key is not { Length: >= 32 })
        {
            logger.LogError("Relay:Key fehlt oder ist kürzer als 32 Zeichen – Relay-Verbindung wird nicht aufgebaut.");
            return;
        }

        _local.BaseAddress = new Uri(LocalBaseUrl());
        var tunnelUri = new UriBuilder(new Uri(new Uri(options.Url.TrimEnd('/') + "/"), RelayProtocol.TunnelPath.TrimStart('/')));
        tunnelUri.Scheme = tunnelUri.Scheme == "https" ? "wss" : "ws";

        var delay = TimeSpan.FromSeconds(1);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var socket = new ClientWebSocket();
                socket.Options.SetRequestHeader(RelayProtocol.KeyHeader, options.Key);
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                await socket.ConnectAsync(tunnelUri.Uri, stop);
                logger.LogInformation("Mit Relay {Url} verbunden.", options.Url);
                delay = TimeSpan.FromSeconds(1);
                await ServeAsync(socket, stop);
                logger.LogWarning("Verbindung zum Relay beendet – neuer Versuch.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                logger.LogWarning("Relay {Url} nicht erreichbar ({Message}) – neuer Versuch in {Delay} s.", options.Url, ex.Message, delay.TotalSeconds);
            }

            try { await Task.Delay(delay, stop); } catch (OperationCanceledException) { return; }
            delay = TimeSpan.FromSeconds(Math.Min(delay.TotalSeconds * 2, 30));
        }
    }

    private async Task ServeAsync(ClientWebSocket socket, CancellationToken stop)
    {
        using var sendLock = new SemaphoreSlim(1, 1);
        while (socket.State == WebSocketState.Open)
        {
            var message = await TunnelFrames.ReceiveAsync(socket, stop);
            if (message is null) return;
            var request = JsonSerializer.Deserialize<TunnelRequest>(message);
            if (request is null) continue;

            // Jede Anfrage unabhängig bearbeiten, damit eine langsame die anderen nicht aufhält
            _ = Task.Run(async () =>
            {
                var response = await ForwardAsync(request, stop);
                await sendLock.WaitAsync(stop);
                try { await TunnelFrames.SendAsync(socket, JsonSerializer.SerializeToUtf8Bytes(response), stop); }
                catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or OperationCanceledException) { }
                finally { sendLock.Release(); }
            }, stop);
        }
    }

    private async Task<TunnelResponse> ForwardAsync(TunnelRequest request, CancellationToken stop)
    {
        try
        {
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.PathAndQuery.TrimStart('/'));
            if (request.Body.Length > 0) message.Content = new ByteArrayContent(request.Body);
            foreach (var (name, values) in request.Headers)
            {
                if (HopByHop.Contains(name)) continue;
                if (!message.Headers.TryAddWithoutValidation(name, values))
                    message.Content?.Headers.TryAddWithoutValidation(name, values);
            }

            using var response = await _local.SendAsync(message, stop);
            var body = await response.Content.ReadAsByteArrayAsync(stop);
            var headers = response.Headers.Concat(response.Content.Headers)
                .Where(h => !HopByHop.Contains(h.Key))
                .ToDictionary(h => h.Key, h => h.Value.ToArray());
            return new TunnelResponse(request.Id, (int)response.StatusCode, headers, body);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            logger.LogWarning("Weitergabe an den lokalen Controller fehlgeschlagen: {Message}", ex.Message);
            return new TunnelResponse(request.Id, StatusCodes.Status502BadGateway, [], []);
        }
    }

    private string LocalBaseUrl()
    {
        var url = options.LocalUrl ?? (config["Urls"] ?? "http://localhost:5080").Split(';')[0];
        return url.Replace("//+", "//localhost").Replace("//*", "//localhost").Replace("//0.0.0.0", "//localhost").TrimEnd('/') + "/";
    }

    public override void Dispose()
    {
        _local.Dispose();
        base.Dispose();
    }
}
