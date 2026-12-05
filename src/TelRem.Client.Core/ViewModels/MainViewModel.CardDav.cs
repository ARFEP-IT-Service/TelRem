using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

// CardDAV-Adressbuch als weitere (nur lesende) Kontaktquelle
public sealed partial class MainViewModel
{
    private static readonly TimeSpan CardDavInterval = TimeSpan.FromMinutes(15);

    private readonly CardDavClient _cardDav = new();
    private readonly CardDavCache _cardDavCache = new();
    private List<CardDavContact> _cardDavContacts = [];
    private DateTimeOffset? _cardDavSyncedAt;
    private CardDavCertificateException? _pendingCertificate;
    /// <summary>Im Formular bereits bestätigtes Zertifikat – gilt weiter, wenn z. B. nur das Passwort falsch war.</summary>
    private string? _trustedFingerprint;

    [ObservableProperty] private string _cardDavUrl = "";
    [ObservableProperty] private string _cardDavUser = "";
    [ObservableProperty] private string _cardDavPassword = "";
    [ObservableProperty] private string _cardDavStatus = "";
    [ObservableProperty] private bool _isCardDavBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCardDavForm))]
    private bool _isCardDavConnected;

    /// <summary>Beschreibung eines nicht vertrauenswürdigen Zertifikats, über das der Benutzer entscheiden muss.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCertificatePrompt))]
    private string _certificatePrompt = "";

    public bool ShowCardDavForm => !IsCardDavConnected;
    public bool HasCertificatePrompt => CertificatePrompt.Length > 0;

    private void InitializeCardDav()
    {
        if (_settings.CardDav is not { } dav) return;

        CardDavUrl = dav.Url;
        CardDavUser = dav.Username;
        IsCardDavConnected = true;
        if (_cardDavCache.Load() is { } snapshot)
        {
            _cardDavContacts = snapshot.Contacts;
            _cardDavSyncedAt = snapshot.SyncedAt;
        }
        UpdateCardDavStatus();
        _ = SyncCardDavAsync(quiet: true);
    }

    /// <summary>Erstes Verbinden: prüft Adresse und Zugangsdaten, speichert sie erst bei Erfolg.</summary>
    [RelayCommand]
    private async Task ConnectCardDavAsync()
    {
        if (string.IsNullOrWhiteSpace(CardDavUrl)) { CardDavStatus = "Bitte die Adresse des Adressbuchs eintragen."; return; }
        await FetchCardDavAsync(new CardDavSettings(CardDavUrl.Trim(), CardDavUser.Trim(), CardDavPassword, _trustedFingerprint), quiet: false);
    }

    /// <summary>Der Benutzer vertraut dem angezeigten (z. B. selbst ausgestellten) Zertifikat: merken und erneut versuchen.</summary>
    [RelayCommand]
    private async Task TrustCertificateAsync()
    {
        if (_pendingCertificate is not { } cert) return;
        var settings = _settings.CardDav ?? new CardDavSettings(CardDavUrl.Trim(), CardDavUser.Trim(), CardDavPassword);
        _trustedFingerprint = cert.Fingerprint;
        _pendingCertificate = null;
        CertificatePrompt = "";
        await FetchCardDavAsync(settings with { PinnedCertificate = cert.Fingerprint }, quiet: false);
    }

    [RelayCommand]
    private void RejectCertificate()
    {
        _pendingCertificate = null;
        CertificatePrompt = "";
        CardDavStatus = "Nicht verbunden – dem Zertifikat wurde nicht vertraut.";
    }

    [RelayCommand]
    private Task SyncCardDavAsync() => SyncCardDavAsync(quiet: false);

    private async Task SyncCardDavAsync(bool quiet)
    {
        if (_settings.CardDav is { } dav) await FetchCardDavAsync(dav, quiet);
    }

    [RelayCommand]
    private void DisconnectCardDav()
    {
        _settings.CardDav = null;
        _store.Save(_settings);
        try { _cardDavCache.Clear(); } catch (IOException) { }
        _cardDavContacts = [];
        _cardDavSyncedAt = null;
        _trustedFingerprint = null;
        _pendingCertificate = null;
        CertificatePrompt = "";
        CardDavPassword = "";
        IsCardDavConnected = false;
        CardDavStatus = "";
        RebuildContacts();
    }

    /// <param name="quiet">Automatischer Abgleich: bei Fehlern die vorhandenen Kontakte behalten und nur den Status anpassen.</param>
    private async Task FetchCardDavAsync(CardDavSettings settings, bool quiet)
    {
        if (IsCardDavBusy) return;
        IsCardDavBusy = true;
        if (!quiet) CardDavStatus = "Lade Adressbuch …";
        try
        {
            var contacts = await _cardDav.FetchAsync(settings.Url, settings.Username, settings.Password, settings.PinnedCertificate);

            _cardDavContacts = contacts;
            _cardDavSyncedAt = DateTimeOffset.Now;
            _settings.CardDav = settings;
            _store.Save(_settings);
            try { _cardDavCache.Save(new CardDavCache.Snapshot(_cardDavSyncedAt.Value, contacts)); } catch (IOException) { }

            _pendingCertificate = null;
            CertificatePrompt = "";
            CardDavPassword = "";
            IsCardDavConnected = true;
            UpdateCardDavStatus();
            RebuildContacts();
        }
        catch (CardDavCertificateException ex)
        {
            // Auch ein bisher vertrautes Zertifikat kann sich ändern – dann erneut fragen statt still weiterzumachen
            _pendingCertificate = ex;
            CertificatePrompt =
                $"Windows vertraut dem Zertifikat dieses Servers nicht (z. B. selbst ausgestellt).\n" +
                $"Aussteller: {ex.Subject}\nGültig bis: {ex.NotAfter:dd.MM.yyyy}\nFingerabdruck (SHA-256): {FormatFingerprint(ex.Fingerprint)}";
            CardDavStatus = quiet ? "Abgleich angehalten: Das Zertifikat des Servers hat sich geändert." : "";
        }
        catch (CardDavException ex)
        {
            CardDavStatus = quiet && _cardDavSyncedAt is not null
                ? $"{StatusPrefix()} · letzter Abgleich fehlgeschlagen: {ex.Message}"
                : ex.Message;
        }
        finally { IsCardDavBusy = false; }
    }

    private async Task PollCardDavAsync()
    {
        if (_settings.CardDav is null || HasCertificatePrompt) return;
        if (_cardDavSyncedAt is { } last && DateTimeOffset.Now - last < CardDavInterval) return;
        await SyncCardDavAsync(quiet: true);
    }

    private void UpdateCardDavStatus() => CardDavStatus = StatusPrefix();

    private string StatusPrefix()
    {
        var people = _cardDavContacts.Select(c => c.Name).Distinct().Count();
        var when = _cardDavSyncedAt is { } t ? $", abgeglichen {t.ToLocalTime():dd.MM. HH:mm}" : "";
        return $"{people} Kontakte mit {_cardDavContacts.Count} Nummern{when}";
    }

    /// <summary>"AB12CD…" -> "AB:12:CD:…" (gekürzt lesbar, vollständig im Tooltip nicht nötig – der ganze Wert wird verglichen).</summary>
    private static string FormatFingerprint(string hex) =>
        string.Join(':', Enumerable.Range(0, hex.Length / 2).Select(i => hex.Substring(i * 2, 2)));
}
