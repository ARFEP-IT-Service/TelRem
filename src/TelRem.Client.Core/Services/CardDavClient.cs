using System.Net;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace TelRem.Client.Services;

/// <summary>Eine Telefonnummer aus einem CardDAV-Adressbuch; <c>Kind</c> ist z. B. "Mobil" oder "Arbeit".</summary>
public sealed record CardDavContact(string Name, string Number, string? Kind);

public class CardDavException(string message) : Exception(message);

/// <summary>Der Server zeigt ein Zertifikat, dem Windows nicht vertraut (z. B. selbst ausgestellt).</summary>
public sealed class CardDavCertificateException(string fingerprint, string subject, DateTime notAfter)
    : CardDavException("Das Zertifikat des Servers ist nicht vertrauenswürdig.")
{
    /// <summary>SHA-256 des Zertifikats (hex) – wird gespeichert, wenn der Benutzer ihm ausdrücklich vertraut.</summary>
    public string Fingerprint { get; } = fingerprint;
    public string Subject { get; } = subject;
    public DateTime NotAfter { get; } = notAfter;
}

/// <summary>Liest ein CardDAV-Adressbuch (nur lesend): alle Kontakte mit ihren Telefonnummern.</summary>
public sealed class CardDavClient
{
    private static readonly XNamespace CardNs = "urn:ietf:params:xml:ns:carddav";

    private const string Query =
        """<?xml version="1.0" encoding="utf-8"?><card:addressbook-query xmlns:d="DAV:" xmlns:card="urn:ietf:params:xml:ns:carddav"><d:prop><d:getetag/><card:address-data><card:prop name="FN"/><card:prop name="N"/><card:prop name="ORG"/><card:prop name="TEL"/></card:address-data></d:prop></card:addressbook-query>""";

    /// <param name="pinnedFingerprint">Fingerabdruck eines Zertifikats, dem der Benutzer trotz fehlender Kette vertraut.</param>
    public async Task<List<CardDavContact>> FetchAsync(string url, string username, string password, string? pinnedFingerprint, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(url.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http"))
            throw new CardDavException("Die Adresse muss mit https:// beginnen.");
        // Das Passwort geht bei jeder Anfrage mit – unverschlüsselt nur zum Testen auf dem eigenen Rechner
        if (uri.Scheme == "http" && !uri.IsLoopback)
            throw new CardDavException("Aus Sicherheitsgründen wird nur https:// unterstützt.");

        X509Certificate2? rejected = null;
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            if (cert is null) return false;
            var presented = new X509Certificate2(cert);
            if (pinnedFingerprint is not null && Fingerprint(presented).Equals(pinnedFingerprint, StringComparison.OrdinalIgnoreCase))
                return true;
            rejected = presented;
            return false;
        };

        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}")));

        try
        {
            using var report = new HttpRequestMessage(new HttpMethod("REPORT"), uri)
            {
                Content = new StringContent(Query, Encoding.UTF8, "application/xml"),
            };
            report.Headers.Add("Depth", "1");
            using var response = await http.SendAsync(report, ct);

            string vcards;
            if (response.StatusCode == HttpStatusCode.MultiStatus)
            {
                var xml = XDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                vcards = string.Join("\n", xml.Descendants(CardNs + "address-data").Select(e => e.Value));
            }
            else
            {
                ThrowForStatus(response.StatusCode);
                // Server ohne REPORT-Unterstützung: viele liefern das ganze Adressbuch auch per GET
                using var get = await http.GetAsync(uri, ct);
                ThrowForStatus(get.StatusCode);
                if (!get.IsSuccessStatusCode)
                    throw new CardDavException($"Der Server antwortet mit {(int)get.StatusCode} – ist das die Adresse eines Adressbuchs?");
                vcards = await get.Content.ReadAsStringAsync(ct);
            }

            return VCard.Parse(vcards);
        }
        catch (HttpRequestException ex) when (rejected is not null || ex.InnerException is AuthenticationException)
        {
            if (rejected is null) throw new CardDavException("Die verschlüsselte Verbindung konnte nicht aufgebaut werden.");
            throw new CardDavCertificateException(Fingerprint(rejected), rejected.Subject, rejected.NotAfter);
        }
        catch (HttpRequestException)
        {
            throw new CardDavException("Der Server ist nicht erreichbar – Adresse und Netzwerk prüfen.");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new CardDavException("Der Server antwortet nicht (Zeitüberschreitung).");
        }
        catch (System.Xml.XmlException)
        {
            throw new CardDavException("Die Antwort des Servers ist kein gültiges CardDAV.");
        }
    }

    private static void ThrowForStatus(HttpStatusCode status)
    {
        switch (status)
        {
            case HttpStatusCode.Unauthorized: throw new CardDavException("Benutzername oder Passwort falsch.");
            case HttpStatusCode.Forbidden: throw new CardDavException("Kein Zugriff auf dieses Adressbuch.");
            case HttpStatusCode.NotFound: throw new CardDavException("Adressbuch nicht gefunden – Adresse prüfen.");
            case HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect:
                throw new CardDavException("Der Server leitet auf eine andere Adresse um – bitte die genaue Adresse des Adressbuchs eintragen.");
        }
    }

    public static string Fingerprint(X509Certificate2 cert) => Convert.ToHexString(SHA256.HashData(cert.RawData));
}

/// <summary>Zuletzt geladenes Adressbuch, damit die Kontakte auch ohne Verbindung da sind.</summary>
public sealed class CardDavCache
{
    private readonly string _path = Path.Combine(AppPaths.DataDir, "carddav.json");

    public sealed record Snapshot(DateTimeOffset SyncedAt, List<CardDavContact> Contacts);

    public Snapshot? Load()
    {
        try
        {
            return File.Exists(_path) ? JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(_path), AppPaths.Json) : null;
        }
        catch (JsonException) { return null; }
    }

    public void Save(Snapshot snapshot)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(snapshot, AppPaths.Json));
    }

    public void Clear()
    {
        if (File.Exists(_path)) File.Delete(_path);
    }
}

/// <summary>Kleiner vCard-Leser (2.1, 3.0, 4.0): Name und Telefonnummern, mehr braucht das Telefon nicht.</summary>
public static class VCard
{
    public static List<CardDavContact> Parse(string text)
    {
        var result = new List<CardDavContact>();
        string? fn = null, n = null, org = null;
        var tels = new List<(string Number, string? Kind)>();

        foreach (var (name, parameters, value) in Properties(text))
        {
            switch (name)
            {
                case "BEGIN" when value.Equals("VCARD", StringComparison.OrdinalIgnoreCase):
                    fn = n = org = null;
                    tels.Clear();
                    break;
                case "FN": fn ??= Unescape(value); break;
                case "N":
                    // Nachname;Vorname;weitere;Titel;Zusatz
                    var parts = SplitUnescaped(value);
                    n ??= string.Join(' ', new[] { parts.ElementAtOrDefault(1), parts.ElementAtOrDefault(0) }.Where(p => !string.IsNullOrWhiteSpace(p))).Trim();
                    break;
                case "ORG": org ??= SplitUnescaped(value).FirstOrDefault(); break;
                case "TEL":
                    var number = value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase) ? value[4..] : value;
                    number = Unescape(number).Trim();
                    if (number.Length > 0 && tels.All(t => t.Number != number)) tels.Add((number, Kind(parameters)));
                    break;
                case "END" when value.Equals("VCARD", StringComparison.OrdinalIgnoreCase):
                    var display = new[] { fn, n, org }.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();
                    if (display is not null)
                        result.AddRange(tels.Select(t => new CardDavContact(display, t.Number, t.Kind)));
                    break;
            }
        }
        return result;
    }

    /// <summary>Zerlegt den Text in Eigenschaften: Name (ohne Gruppe, groß), Parameter (groß) und Wert.</summary>
    private static IEnumerable<(string Name, string Parameters, string Value)> Properties(string text)
    {
        // Fortsetzungszeilen: beginnen mit Leerzeichen/Tab; bei Quoted-Printable endet die Vorzeile auf "="
        var lines = new List<StringBuilder>(); // StringBuilder: eingebettete Fotos bestehen aus tausenden Fortsetzungszeilen
        foreach (var raw in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (lines.Count > 0 && raw.Length > 0 && raw[0] is ' ' or '\t')
                lines[^1].Append(raw, 1, raw.Length - 1);
            else if (lines.Count > 0 && lines[^1].Length > 0 && lines[^1][^1] == '=' && IsQuotedPrintable(lines[^1]))
                lines[^1].Remove(lines[^1].Length - 1, 1).Append(raw);
            else
                lines.Add(new StringBuilder(raw));
        }

        foreach (var line in lines.Select(l => l.ToString()))
        {
            // Fotos, Schlüssel usw. gar nicht erst zerlegen
            if (line.Length > 4096) continue;
            var colon = IndexOutsideQuotes(line, ':');
            if (colon <= 0) continue;
            var head = line[..colon];
            var value = line[(colon + 1)..];
            var semicolon = head.IndexOf(';');
            var name = (semicolon < 0 ? head : head[..semicolon]).ToUpperInvariant();
            var parameters = semicolon < 0 ? "" : head[(semicolon + 1)..].ToUpperInvariant();
            var dot = name.LastIndexOf('.'); // Gruppe wie "item1.TEL"
            if (dot >= 0) name = name[(dot + 1)..];
            if (parameters.Contains("QUOTED-PRINTABLE")) value = DecodeQuotedPrintable(value, parameters);
            yield return (name, parameters, value);
        }
    }

    private static bool IsQuotedPrintable(StringBuilder line)
    {
        // Nur der Kopf der Zeile (vor dem Wert) ist interessant
        var head = line.ToString(0, Math.Min(line.Length, 200));
        return head.Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
    }

    private static string? Kind(string parameters)
    {
        bool Has(string type) => parameters.Split(';', ',', '=', '"').Contains(type);
        return Has("FAX") ? "Fax"
             : Has("CELL") ? "Mobil"
             : Has("WORK") ? "Arbeit"
             : Has("HOME") ? "Privat"
             : null;
    }

    private static int IndexOutsideQuotes(string s, char c)
    {
        var quoted = false;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '"') quoted = !quoted;
            else if (s[i] == c && !quoted) return i;
        }
        return -1;
    }

    private static List<string> SplitUnescaped(string value)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 1 < value.Length) { current.Append(value[i]).Append(value[++i]); }
            else if (value[i] == ';') { parts.Add(Unescape(current.ToString())); current.Clear(); }
            else current.Append(value[i]);
        }
        parts.Add(Unescape(current.ToString()));
        return parts;
    }

    private static string Unescape(string value) =>
        value.Replace("\\n", " ").Replace("\\N", " ").Replace("\\,", ",").Replace("\\;", ";").Replace("\\\\", "\\");

    private static string DecodeQuotedPrintable(string value, string parameters)
    {
        var bytes = new List<byte>();
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '=' && i + 2 < value.Length && Uri.IsHexDigit(value[i + 1]) && Uri.IsHexDigit(value[i + 2]))
            {
                bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
                i += 2;
            }
            else bytes.Add((byte)value[i]);
        }
        var encoding = parameters.Contains("ISO-8859-1") || parameters.Contains("LATIN1") ? Encoding.Latin1 : Encoding.UTF8;
        return encoding.GetString(bytes.ToArray());
    }
}
