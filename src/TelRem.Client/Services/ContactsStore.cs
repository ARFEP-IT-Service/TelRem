using System.Text.Json;

namespace TelRem.Client.Services;

public sealed record Contact(Guid Id, string Name, string Number);

/// <summary>Eigene Kontakte als JSON-Datei. Zentrale Kontakte kommen aus dem Profil des Controllers.</summary>
public sealed class ContactsStore
{
    private readonly string _path = Path.Combine(AppPaths.DataDir, "contacts.json");

    public List<Contact> Load()
    {
        try
        {
            return File.Exists(_path)
                ? JsonSerializer.Deserialize<List<Contact>>(File.ReadAllText(_path), AppPaths.Json) ?? []
                : [];
        }
        catch (JsonException)
        {
            return []; // beschädigte Datei: lieber ohne Kontakte starten als gar nicht
        }
    }

    public void Save(IEnumerable<Contact> contacts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(contacts, AppPaths.Json));
    }
}

public static class PhoneNumbers
{
    /// <summary>Nur Ziffern; "+49…" und "0049…" werden wie "0…" behandelt, damit Schreibweisen zusammenpassen.</summary>
    public static string Normalize(string number)
    {
        var s = number.Trim();
        var at = s.IndexOf('@');
        if (at > 0) s = s[..at]; // SIP-Adresse: nur der Teil vor dem @
        var plus = s.StartsWith('+');
        var digits = new string(s.Where(char.IsDigit).ToArray());
        if (plus) digits = "00" + digits;
        return digits.StartsWith("0049") ? "0" + digits[4..] : digits;
    }

    /// <summary>Gleiche Nummer? Kurze Nummern (Nebenstellen) müssen exakt passen, lange dürfen sich in der Vorwahl-Schreibweise unterscheiden.</summary>
    public static bool Match(string a, string b)
    {
        var x = Normalize(a);
        var y = Normalize(b);
        if (x.Length == 0 || y.Length == 0) return false;
        if (x == y) return true;
        if (x.Length < 7 || y.Length < 7) return false;
        var (longer, shorter) = x.Length >= y.Length ? (x, y) : (y, x);
        return longer.EndsWith(shorter.TrimStart('0')) && shorter.TrimStart('0').Length >= 7;
    }
}
