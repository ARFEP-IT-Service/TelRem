using CommunityToolkit.Mvvm.ComponentModel;
using TelRem.Client.Services;
using TelRem.Client.Sip;
using TelRem.Shared;

namespace TelRem.Client.ViewModels;

/// <summary>Taste des Wählfelds.</summary>
public sealed record DialKey(string Digit, string Letters);

public sealed partial class AccountItem(SipAccountConfig config, bool isLocal) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Label))]
    private SipAccountConfig _config = config;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText), nameof(IsRegistered), nameof(IsFailed), nameof(IsBusy))]
    private RegistrationState _state = RegistrationState.Unregistered;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string? _reason;

    /// <summary>Sicherheitsabfrage vor dem Entfernen ist sichtbar.</summary>
    [ObservableProperty] private bool _confirmingDelete;

    public string Label => Config.Label;
    /// <summary>Lokal angelegt (bearbeitbar) – im Gegensatz zu vom Controller verwalteten Konten.</summary>
    public bool IsLocal { get; } = isLocal;

    public bool IsRegistered => State == RegistrationState.Registered;
    public bool IsFailed => State == RegistrationState.Failed;
    public bool IsBusy => State == RegistrationState.Registering;

    public string StatusText => State switch
    {
        RegistrationState.Registered => "Verbunden",
        RegistrationState.Registering => "Verbindet …",
        RegistrationState.Failed => string.IsNullOrWhiteSpace(Reason) ? "Anmeldung fehlgeschlagen" : $"Fehler: {Reason}",
        _ => "Nicht verbunden",
    };
}

/// <param name="showAccount">In der Ansicht "Alle Konten": Kontobezeichnung mit anzeigen.</param>
public sealed class HistoryItem(CallRecord record, bool showAccount = false)
{
    public CallRecord Record { get; } = record;

    public string Title => string.IsNullOrWhiteSpace(Record.Name) ? Record.Number : Record.Name;
    public bool HasNoName => string.IsNullOrWhiteSpace(Record.Name);
    public bool IsMissed => Record.Direction == CallDirection.Missed;
    public bool IsIncoming => Record.Direction == CallDirection.Incoming;
    public bool IsOutgoing => Record.Direction == CallDirection.Outgoing;

    public string Detail
    {
        get
        {
            var local = Record.Time.ToLocalTime();
            var day = local.Date == DateTime.Today ? "Heute"
                    : local.Date == DateTime.Today.AddDays(-1) ? "Gestern"
                    : local.ToString("dd.MM.yyyy");
            // Die Richtung zeigt das Symbol; nur "Verpasst" steht zusätzlich als Wort da
            var text = $"{day}, {local:HH:mm}";
            if (IsMissed) text = $"Verpasst · {text}";
            if (Record.DurationSeconds > 0) text += $" · {FormatDuration(Record.DurationSeconds)}";
            // Bei Einträgen mit Namen die Nummer dazuschreiben
            if (!string.IsNullOrWhiteSpace(Record.Name)) text = $"{Record.Number} · {text}";
            if (!IsOutgoing && !string.IsNullOrWhiteSpace(Record.CalledNumber)) text += $" · an {Record.CalledNumber}";
            return showAccount && !string.IsNullOrWhiteSpace(Record.AccountLabel) ? $"{text} · {Record.AccountLabel}" : text;
        }
    }

    public static string FormatDuration(int seconds) =>
        seconds >= 3600 ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}" : $"{seconds / 60}:{seconds % 60:00}";
}

/// <summary>Formular zum Anlegen/Bearbeiten eines lokalen SIP-Kontos.</summary>
public sealed partial class AccountEditViewModel : ObservableObject
{
    public static IReadOnlyList<string> Transports { get; } = ["UDP", "TCP", "TLS"];
    public static IReadOnlyList<string> SrtpModes { get; } = ["Aus", "Optional", "Pflicht"];

    private readonly SipAccountConfig? _existing;

    public AccountEditViewModel(SipAccountConfig? existing, FritzBoxLogin? fritzBox = null)
    {
        _existing = existing;
        HasFritzPassword = fritzBox is not null;
        _fritzUser = fritzBox?.Username ?? "";
        _fritzAllDevices = fritzBox?.AllDevices ?? false;
        if (existing is null) return;

        _label = existing.Label;
        _displayName = existing.DisplayName;
        _username = existing.Username;
        _authUsername = existing.AuthUsername == existing.Username ? "" : existing.AuthUsername;
        _domain = existing.Domain;
        _proxy = existing.Proxy ?? "";
        _transport = Transports[existing.Transport switch { SipTransport.Tcp => 1, SipTransport.Tls or SipTransport.Wss => 2, _ => 0 }];
        _srtp = SrtpModes[(int)existing.Srtp];
    }

    public bool IsNew => _existing is null;
    public string Title => IsNew ? "Neues Konto" : "Konto bearbeiten";
    public string PasswordHint => IsNew ? "Passwort" : "Neues Passwort (leer = unverändert)";

    [ObservableProperty] private string _label = "";
    [ObservableProperty] private string _displayName = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _authUsername = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private string _domain = "";
    [ObservableProperty] private string _proxy = "";
    [ObservableProperty] private string _transport = Transports[0];
    [ObservableProperty] private string _srtp = SrtpModes[1];
    [ObservableProperty] private string _error = "";

    // ---- Anrufliste der FritzBox (optional) ----
    [ObservableProperty] private string _fritzUser = "";
    [ObservableProperty] private string _fritzPassword = "";
    [ObservableProperty] private bool _fritzAllDevices;
    public bool HasFritzPassword { get; }
    public string FritzPasswordHint => HasFritzPassword ? "Passwort (leer = unverändert)" : "Passwort des FritzBox-Benutzers";

    /// <summary>Liefert die Konfiguration oder null (dann steht der Grund in <see cref="Error"/>).</summary>
    public SipAccountConfig? Build()
    {
        var user = Username.Trim();
        var domain = Domain.Trim();
        if (user.Length == 0) { Error = "Bitte den Benutzer bzw. die Nebenstelle eintragen."; return null; }
        if (domain.Length == 0) { Error = "Bitte den SIP-Server eintragen."; return null; }
        if (user.Contains(' ') || domain.Contains(' ')) { Error = "Benutzer und Server dürfen keine Leerzeichen enthalten."; return null; }

        Error = "";
        return new SipAccountConfig(
            Id: _existing?.Id ?? Guid.NewGuid(),
            Label: Label.Trim() is { Length: > 0 } label ? label : $"{user}@{domain}",
            DisplayName: DisplayName.Trim() is { Length: > 0 } name ? name : user,
            Username: user,
            AuthUsername: AuthUsername.Trim() is { Length: > 0 } auth ? auth : user,
            Password: !IsNew && Password.Length == 0 ? _existing!.Password : Password,
            Domain: domain,
            Proxy: Proxy.Trim() is { Length: > 0 } proxy ? proxy : null,
            Transport: (SipTransport)Math.Max(0, Transports.ToList().IndexOf(Transport)),
            Srtp: (SrtpMode)Math.Max(0, SrtpModes.ToList().IndexOf(Srtp)),
            RegisterExpiresSeconds: _existing?.RegisterExpiresSeconds ?? 300);
    }
}
