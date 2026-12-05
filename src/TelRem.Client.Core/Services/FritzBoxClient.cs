using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;

namespace TelRem.Client.Services;

/// <summary>Zugang zu einer FritzBox, um deren Anrufliste zu lesen (FritzBox-Benutzer, nicht das SIP-Konto).</summary>
/// <param name="AllDevices">Auch Gespräche anderer Telefone der Box anzeigen.</param>
/// <param name="PinnedCertificate">Fingerabdruck des beim ersten Abruf gesehenen Zertifikats der Box.</param>
public sealed record FritzBoxLogin(string Username, string Password, bool AllDevices = false, string? PinnedCertificate = null);

public sealed record FritzCall(DateTimeOffset Time, CallDirection Direction, string Number, string? Name, int DurationSeconds, string Device,
    string? CalledNumber = null);

public sealed record FritzCallList(List<FritzCall> Calls, string? OwnDevice, string? Certificate);

public sealed class FritzBoxException(string message) : Exception(message);

/// <summary>
/// Liest die Anrufliste einer FritzBox über TR-064 (HTTPS-Port 49443, Anmeldung per Digest).
/// Das Zertifikat der Box ist selbst ausgestellt: Beim ersten Abruf wird sein Fingerabdruck gemerkt,
/// danach wird nur noch genau dieses Zertifikat akzeptiert.
/// </summary>
public sealed class FritzBoxClient
{
    private const int MaxCalls = 300;
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";

    /// <param name="sipUsername">Benutzername des SIP-Kontos – damit wird das eigene Telefon in der Box gefunden.</param>
    public async Task<FritzCallList> FetchAsync(string server, FritzBoxLogin login, string sipUsername, CancellationToken ct = default)
    {
        var host = server.Trim();
        var colon = host.LastIndexOf(':');
        if (colon > 0) host = host[..colon];
        var baseUri = new Uri($"https://{host}:49443/");

        string? seen = null;
        var certificateChanged = false;
        using var handler = new HttpClientHandler
        {
            Credentials = new NetworkCredential(login.Username, login.Password),
            ServerCertificateCustomValidationCallback = (_, cert, _, errors) =>
            {
                if (cert is null) return false;
                seen = CardDavClient.Fingerprint(cert);
                if (errors == SslPolicyErrors.None || login.PinnedCertificate is null) return true;
                certificateChanged = !seen.Equals(login.PinnedCertificate, StringComparison.OrdinalIgnoreCase);
                return !certificateChanged;
            },
        };
        using var http = new HttpClient(handler) { BaseAddress = baseUri, Timeout = TimeSpan.FromSeconds(20) };

        try
        {
            var response = await CallAsync(http, "X_AVM-DE_OnTel:1", "upnp/control/x_contact", "GetCallList", "", ct);
            var listUrl = response.Descendants("NewCallListURL").FirstOrDefault()?.Value
                          ?? throw new FritzBoxException("Die FritzBox hat keine Anrufliste geliefert.");

            var ownDevice = login.AllDevices ? null : await FindDeviceAsync(http, sipUsername, ct);

            using var list = await http.GetAsync($"{listUrl}&max={MaxCalls}", ct);
            if (!list.IsSuccessStatusCode) throw new FritzBoxException($"Anrufliste nicht abrufbar ({(int)list.StatusCode}).");
            var calls = Parse(XDocument.Parse(await list.Content.ReadAsStringAsync(ct)));

            // Ohne "alle Geräte": Gespräche des eigenen Telefons und alle verpassten Anrufe (die haben kein Gerät)
            if (ownDevice is not null)
                calls = calls.Where(c => c.Device.Length == 0 || c.Device == ownDevice || c.Direction == CallDirection.Missed).ToList();

            return new FritzCallList(calls, ownDevice, seen);
        }
        catch (HttpRequestException) when (certificateChanged)
        {
            throw new FritzBoxException("Das Zertifikat der FritzBox hat sich geändert. Zugang im Konto erneut speichern, um ihm wieder zu vertrauen.");
        }
        catch (HttpRequestException)
        {
            throw new FritzBoxException("FritzBox nicht erreichbar.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FritzBoxException("FritzBox antwortet nicht.");
        }
        catch (System.Xml.XmlException)
        {
            throw new FritzBoxException("Unerwartete Antwort der FritzBox.");
        }
    }

    /// <summary>Name des Telefoniegeräts ("IP-Telefon 1"), das zum SIP-Benutzer gehört; null, wenn nicht ermittelbar.</summary>
    private static async Task<string?> FindDeviceAsync(HttpClient http, string sipUsername, CancellationToken ct)
    {
        try
        {
            var count = await CallAsync(http, "X_VoIP:1", "upnp/control/x_voip", "X_AVM-DE_GetNumberOfClients", "", ct);
            var n = int.TryParse(count.Descendants("NewX_AVM-DE_NumberOfClients").FirstOrDefault()?.Value, out var parsed) ? parsed : 0;
            for (var i = 0; i < Math.Min(n, 20); i++)
            {
                var client = await CallAsync(http, "X_VoIP:1", "upnp/control/x_voip", "X_AVM-DE_GetClient2",
                    $"<NewX_AVM-DE_ClientIndex>{i}</NewX_AVM-DE_ClientIndex>", ct);
                if (client.Descendants("NewX_AVM-DE_ClientUsername").FirstOrDefault()?.Value == sipUsername)
                    return client.Descendants("NewX_AVM-DE_PhoneName").FirstOrDefault()?.Value;
            }
        }
        catch (FritzBoxException)
        {
            // Dem Benutzer fehlt evtl. das Recht für die Telefonie-Einstellungen: dann eben ohne Gerätefilter
        }
        return null;
    }

    private static async Task<XDocument> CallAsync(HttpClient http, string service, string path, string action, string arguments, CancellationToken ct)
    {
        var urn = $"urn:dslforum-org:service:{service}";
        var body = $"<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"{Soap}\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\">" +
                   $"<s:Body><u:{action} xmlns:u=\"{urn}\">{arguments}</u:{action}></s:Body></s:Envelope>";
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        request.Headers.TryAddWithoutValidation("SOAPACTION", $"\"{urn}#{action}\"");

        using var response = await http.SendAsync(request, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new FritzBoxException("FritzBox-Benutzer oder Passwort falsch.");
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            // 606 = "Action Not Authorized": Benutzer existiert, darf das aber nicht
            throw new FritzBoxException(text.Contains("<errorCode>606")
                ? "Der FritzBox-Benutzer darf die Anrufliste nicht lesen (Berechtigung „Sprachnachrichten, Faxnachrichten, FRITZ!App Fon und Anrufliste“)."
                : $"Die FritzBox meldet einen Fehler ({(int)response.StatusCode}).");
        }
        return XDocument.Parse(text);
    }

    private static List<FritzCall> Parse(XDocument xml)
    {
        var calls = new List<FritzCall>();
        foreach (var call in xml.Descendants("Call"))
        {
            string Field(string name) => call.Element(name)?.Value.Trim() ?? "";

            // 1 = angenommen, 2 = verpasst, 3 = ausgehend, 10 = abgewiesen; 9/11 = läuft gerade (überspringen)
            CallDirection? direction = Field("Type") switch
            {
                "1" => CallDirection.Incoming,
                "2" or "10" => CallDirection.Missed,
                "3" => CallDirection.Outgoing,
                _ => null,
            };
            if (direction is null) continue;
            if (!DateTime.TryParseExact(Field("Date"), "dd.MM.yy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var date)) continue;

            var number = direction == CallDirection.Outgoing ? Field("Called") : Field("Caller");
            var name = Field("Name");
            calls.Add(new FritzCall(date, direction.Value, number.Length == 0 ? "Unbekannt" : number,
                name.Length == 0 ? null : name, ParseDuration(Field("Duration")), Field("Device"),
                // Bei eingehenden Anrufen: welche der eigenen Rufnummern gewählt wurde
                direction != CallDirection.Outgoing && Field("CalledNumber").Length > 0 ? Field("CalledNumber") : null));
        }
        return calls;
    }

    /// <summary>Die FritzBox liefert die Dauer als "Stunden:Minuten" (auf volle Minuten aufgerundet).</summary>
    private static int ParseDuration(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2 && int.TryParse(parts[0], out var h) && int.TryParse(parts[1], out var m) ? (h * 60 + m) * 60 : 0;
    }
}
