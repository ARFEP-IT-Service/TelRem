namespace TelRem.Client.Sip;

/// <summary>Kleine Helfer zum Lesen von SIP-Adressen und -Nachrichten (unabhängig von der Engine).</summary>
public static class SipText
{
    /// <summary>"Name" &lt;sip:0160123@fritz.box;user=phone&gt; -> "0160123"</summary>
    public static string UserPart(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return "";
        var s = uri.Trim();
        var open = s.LastIndexOf('<');
        if (open >= 0)
        {
            var close = s.IndexOf('>', open);
            s = close > open ? s[(open + 1)..close] : s[(open + 1)..];
        }
        foreach (var scheme in new[] { "sips:", "sip:", "tel:" })
            if (s.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) { s = s[scheme.Length..]; break; }

        var end = s.IndexOfAny(['@', ';', '>', ' ']);
        return (end >= 0 ? s[..end] : s).Trim();
    }

    /// <summary>
    /// Welche Rufnummer wurde gewählt? Wichtig, wenn ein Konto auf mehrere Nummern hört. Anlagen übermitteln das
    /// unterschiedlich: im Kopf P-Called-Party-ID, im To-Kopf oder in der Anfragezeile. Entspricht der Wert nur
    /// dem eigenen Kontonamen, sagt er nichts aus – dann null.
    /// </summary>
    public static string? CalledNumber(string? message, string accountUser)
    {
        if (string.IsNullOrEmpty(message)) return null;
        var lines = message.Replace("\r\n", "\n").Split('\n');

        string? Header(params string[] names)
        {
            foreach (var line in lines.Skip(1))
            {
                if (line.Length == 0) break; // Ende der Kopfzeilen
                var colon = line.IndexOf(':');
                if (colon <= 0) continue;
                var name = line[..colon].Trim();
                if (names.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase))) return line[(colon + 1)..];
            }
            return null;
        }

        // Anfragezeile: "INVITE sip:nummer@host SIP/2.0"
        var requestParts = lines[0].Split(' ');
        var candidates = new[]
        {
            UserPart(Header("P-Called-Party-ID")),
            UserPart(Header("To", "t")),
            requestParts.Length >= 2 ? UserPart(requestParts[1]) : "",
        };
        return candidates.FirstOrDefault(c => c.Length > 0 && !c.Equals(accountUser, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Intern (Kollege/Nebenstelle) oder extern? Intern sind kurze Nummern bis <paramref name="maxDigits"/> Ziffern,
    /// Nummern mit führendem * oder # (z. B. **620 an der FritzBox) und Namen statt Nummern.
    /// </summary>
    public static bool IsInternal(string? number, int maxDigits)
    {
        var n = (number ?? "").Trim();
        if (n.Length == 0 || n.Equals("anonymous", StringComparison.OrdinalIgnoreCase) || n.Equals("unknown", StringComparison.OrdinalIgnoreCase))
            return false; // unterdrückte Nummer: kommt von außen
        if (n[0] is '*' or '#') return true;
        var digits = n.Count(char.IsDigit);
        if (digits == 0) return true;                     // SIP-Name wie "empfang"
        if (n.Any(char.IsLetter)) return true;
        return digits <= maxDigits && n[0] != '+';
    }

    /// <summary>Soll ein eingehender Anruf wegen "Nicht stören" abgewiesen werden?</summary>
    public static bool RejectedByDnd(bool dnd, bool externalOnly, int internalMaxDigits, string? remoteUri) =>
        dnd && !(externalOnly && IsInternal(UserPart(remoteUri), internalMaxDigits));
}
