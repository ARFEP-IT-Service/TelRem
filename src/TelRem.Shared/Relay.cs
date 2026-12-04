using System.Net.WebSockets;

namespace TelRem.Shared;

/// <summary>
/// Protokoll zwischen Relay und Controller: Der Controller baut eine ausgehende WebSocket-Verbindung
/// zum Relay auf; das Relay schickt eingehende HTTP-Anfragen als <see cref="TunnelRequest"/> hindurch
/// und bekommt je Anfrage eine <see cref="TunnelResponse"/> zurück (Zuordnung über <c>Id</c>).
/// </summary>
public static class RelayProtocol
{
    public const string TunnelPath = "/_relay/tunnel";
    public const string HealthPath = "/_relay/health";
    public const string KeyHeader = "X-TelRem-Relay-Key";
    /// <summary>Obergrenze für Anfrage- und Antwortkörper (API-JSON und die Dateien der Verwaltungsoberfläche).</summary>
    public const int MaxBodyBytes = 8 * 1024 * 1024;
}

public sealed record TunnelRequest(
    long Id,
    string Method,
    string PathAndQuery,
    Dictionary<string, string[]> Headers,
    byte[] Body);

public sealed record TunnelResponse(
    long Id,
    int Status,
    Dictionary<string, string[]> Headers,
    byte[] Body);

/// <summary>Eine WebSocket-Nachricht = eine vollständige JSON-Nachricht (auch wenn sie in Teilen ankommt).</summary>
public static class TunnelFrames
{
    public static async Task<byte[]?> ReceiveAsync(WebSocket socket, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            var result = await socket.ReceiveAsync(chunk, ct);
            if (result.MessageType == WebSocketMessageType.Close) return null;
            buffer.Write(chunk, 0, result.Count);
            // Base64 im JSON braucht gut ein Drittel mehr Platz als die Nutzdaten
            if (buffer.Length > RelayProtocol.MaxBodyBytes * 2L) throw new WebSocketException("Nachricht zu groß");
            if (result.EndOfMessage) return buffer.ToArray();
        }
    }

    public static Task SendAsync(WebSocket socket, byte[] message, CancellationToken ct) =>
        socket.SendAsync(message, WebSocketMessageType.Binary, endOfMessage: true, ct);
}
