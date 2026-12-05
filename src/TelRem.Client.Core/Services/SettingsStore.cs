using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using TelRem.Shared;

namespace TelRem.Client.Services;

public static class AppPaths
{
    /// <summary>Ordner für Einstellungen und Verlauf. TELREM_DATA_DIR überschreibt ihn (portabler Betrieb, Tests).</summary>
    public static string DataDir { get; } =
        Environment.GetEnvironmentVariable("TELREM_DATA_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TelRem");

    /// <summary>
    /// Stiller Modus für automatisierte Tests (TELREM_TEST_QUIET=1): Fenster liegen außerhalb des Bildschirms,
    /// nehmen keinen Fokus und es wird kein Ton ausgegeben – damit ein Testlauf den Benutzer nicht stört.
    /// </summary>
    public static bool Quiet { get; } = Environment.GetEnvironmentVariable("TELREM_TEST_QUIET") == "1";

    /// <summary>So weit links vom Bildschirm liegen die Fenster im stillen Modus (Pixel).</summary>
    public const int QuietOffset = 20000;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
}

public enum ClientMode { Standalone, Managed }

public sealed class ClientSettings
{
    public ClientMode Mode { get; set; } = ClientMode.Standalone;
    public string? ControllerUrl { get; set; }
    public string? ControllerUser { get; set; }
    public string? ControllerDisplayName { get; set; }
    /// <summary>Für die automatische Wiederanmeldung; verschlüsselt gespeichert.</summary>
    public string? ControllerRefreshToken { get; set; }
    /// <summary>Lokal angelegte Konten (Standalone). Passwörter verschlüsselt (siehe <see cref="SettingsStore"/>).</summary>
    public List<SipAccountConfig> LocalAccounts { get; set; } = [];
    /// <summary>Zuletzt vom Controller geladenes Profil, damit der Client auch offline starten kann.</summary>
    public ProvisioningProfile? CachedProfile { get; set; }
    /// <summary>Gewählte Audiogeräte (Name); null = Windows-Standardgerät.</summary>
    public string? AudioInput { get; set; }
    public string? AudioOutput { get; set; }
    public string? AudioRing { get; set; }
    /// <summary>Optionales CardDAV-Adressbuch als weitere Kontaktquelle.</summary>
    public CardDavSettings? CardDav { get; set; }
    /// <summary>FritzBox-Zugang je SIP-Konto (Konto-ID), um die Anrufliste der Box als Verlauf zu zeigen.</summary>
    public Dictionary<Guid, FritzBoxLogin> FritzBoxLogins { get; set; } = [];
    /// <summary>Tägliche Suche nach neuen Versionen: null = noch nicht gefragt, sonst die Antwort des Benutzers.</summary>
    public bool? UpdateCheck { get; set; }
    /// <summary>Gefundene Updates ohne Nachfrage laden und installieren (nur bei Installation per Setup).</summary>
    public bool AutoInstallUpdates { get; set; } = true;
    public DateTimeOffset? LastUpdateCheck { get; set; }
    /// <summary>Version, die der Benutzer überspringen möchte.</summary>
    public string? SkippedVersion { get; set; }
    /// <summary>Anklopfen: zweiten Anruf während eines Gesprächs anzeigen statt "besetzt" zu melden.</summary>
    public bool CallWaiting { get; set; } = true;
    /// <summary>Vollständigen SIP-Verkehr protokollieren (Fehlersuche).</summary>
    public bool VerboseLog { get; set; }
    /// <summary>Nicht stören bleibt über einen Neustart hinweg an, bis es ausgeschaltet wird.</summary>
    public bool DoNotDisturb { get; set; }
    /// <summary>Nicht stören nur für externe Anrufer; interne klingeln weiter.</summary>
    public bool DndExternalOnly { get; set; }
    /// <summary>Anrufernummern mit höchstens so vielen Ziffern gelten als intern.</summary>
    public int InternalMaxDigits { get; set; } = 4;
    /// <summary>"System", "Light" oder "Dark".</summary>
    public string Theme { get; set; } = "System";
}

public sealed record CardDavSettings(string Url, string Username, string Password, string? PinnedCertificate = null);

/// <summary>Speichert Einstellungen als JSON; Passwörter und Tokens werden per DPAPI geschützt.</summary>
public sealed class SettingsStore
{
    private readonly string _path = Path.Combine(AppPaths.DataDir, "settings.json");

    public ClientSettings Load()
    {
        if (!File.Exists(_path))
            return new ClientSettings();

        var settings = JsonSerializer.Deserialize<ClientSettings>(File.ReadAllText(_path), AppPaths.Json) ?? new ClientSettings();
        return Transform(settings, Unprotect);
    }

    public void Save(ClientSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        File.WriteAllText(_path, JsonSerializer.Serialize(Transform(settings, Protect), AppPaths.Json));
    }

    /// <summary>Kopie der Einstellungen, in der alle Geheimnisse durch <paramref name="secret"/> gelaufen sind.</summary>
    private static ClientSettings Transform(ClientSettings s, Func<string, string> secret) => new()
    {
        Mode = s.Mode,
        ControllerUrl = s.ControllerUrl,
        ControllerUser = s.ControllerUser,
        ControllerDisplayName = s.ControllerDisplayName,
        ControllerRefreshToken = s.ControllerRefreshToken is { } token ? secret(token) : null,
        AudioInput = s.AudioInput,
        AudioOutput = s.AudioOutput,
        AudioRing = s.AudioRing,
        Theme = s.Theme,
        DoNotDisturb = s.DoNotDisturb,
        DndExternalOnly = s.DndExternalOnly,
        InternalMaxDigits = s.InternalMaxDigits,
        CallWaiting = s.CallWaiting,
        UpdateCheck = s.UpdateCheck,
        AutoInstallUpdates = s.AutoInstallUpdates,
        LastUpdateCheck = s.LastUpdateCheck,
        SkippedVersion = s.SkippedVersion,
        VerboseLog = s.VerboseLog,
        FritzBoxLogins = s.FritzBoxLogins.ToDictionary(p => p.Key, p => p.Value with { Password = secret(p.Value.Password) }),
        CardDav = s.CardDav is { } dav ? dav with { Password = secret(dav.Password) } : null,
        LocalAccounts = s.LocalAccounts.Select(a => a with { Password = secret(a.Password) }).ToList(),
        CachedProfile = s.CachedProfile is { } p
            ? p with { Accounts = p.Accounts.Select(a => a with { Password = secret(a.Password) }).ToList() }
            : null,
    };

    // TODO: Linux/macOS – Secret Service bzw. Keychain verwenden.
    private static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return plain;
        if (PlatformHooks.Protect is { } protect) return "ks:" + protect(plain);
        if (!OperatingSystem.IsWindows()) return plain;
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return "dpapi:" + Convert.ToBase64String(bytes);
    }

    private static string Unprotect(string stored)
    {
        if (stored.StartsWith("ks:") && PlatformHooks.Unprotect is { } unprotect) return unprotect(stored[3..]);
        if (!stored.StartsWith("dpapi:") || !OperatingSystem.IsWindows()) return stored;
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(stored[6..]), null, DataProtectionScope.CurrentUser);
        return Encoding.UTF8.GetString(bytes);
    }
}
