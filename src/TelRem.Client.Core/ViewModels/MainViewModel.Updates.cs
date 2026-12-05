using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

// Updates: bei GitHub nachsehen, das Setup laden, prüfen und still installieren. Ohne Setup-Installation
// (entpacktes ZIP) oder ohne Prüfsumme bleibt es beim Hinweis mit Link in den Browser.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(24);

    private readonly UpdateChecker _updates = new();
    private UpdateInfo? _latest;
    /// <summary>Ein gefundenes Update wartet auf das Ende des Gesprächs.</summary>
    private bool _installPending;

    /// <summary>Die App soll sich beenden – das Setup läuft bereits und startet sie danach wieder.</summary>
    public event Action? ExitRequested;
    /// <summary>Ist das Hauptfenster gerade sichtbar? Danach richtet sich, wie TelRem nach dem Update startet.</summary>
    public Func<bool>? IsWindowVisible { get; set; }

    /// <summary>Einmal täglich bei GitHub nachsehen (nur mit Zustimmung des Benutzers).</summary>
    [ObservableProperty] private bool _updateCheckEnabled;

    /// <summary>Gefundene Updates ohne Nachfrage installieren.</summary>
    [ObservableProperty] private bool _autoInstallUpdates;

    /// <summary>Die einmalige Frage, ob gesucht werden darf, ist noch offen.</summary>
    [ObservableProperty] private bool _showUpdateQuestion;

    /// <summary>Hinweis "Version … ist verfügbar" anzeigen.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrayToolTip))]
    private bool _updateAvailable;

    [ObservableProperty] private string _updateTitle = "";
    /// <summary>Ergebnis der letzten Suche, für die Einstellungen.</summary>
    [ObservableProperty] private string _updateStatus = "";
    [ObservableProperty] private bool _isCheckingUpdates;

    /// <summary>Das Update wird gerade geladen oder das Setup gestartet.</summary>
    [ObservableProperty] private bool _isInstallingUpdate;
    [ObservableProperty] private double _updateProgress;
    [ObservableProperty] private string _updateProgressText = "";

    public string TrayToolTip => (DoNotDisturb, UpdateAvailable) switch
    {
        (true, true) => "TelRem – Nicht stören · Update verfügbar",
        (true, false) => "TelRem – Nicht stören",
        (false, true) => "TelRem – Update verfügbar",
        _ => "TelRem",
    };

    private void InitializeUpdates()
    {
        if (PlatformHooks.IsMobile) return; // auf dem Handy kommen Updates über die APK bzw. den Store
        UpdateCheckEnabled = _settings.UpdateCheck == true;
        AutoInstallUpdates = _settings.AutoInstallUpdates;
        ShowUpdateQuestion = _settings.UpdateCheck is null;
        UpdateChecker.CleanDownloads();
        _ = AutoCheckUpdatesAsync();
    }

    partial void OnUpdateCheckEnabledChanged(bool value)
    {
        ShowUpdateQuestion = false;
        if (_settings.UpdateCheck == value) return;
        _settings.UpdateCheck = value;
        _store.Save(_settings);
        if (value) _ = AutoCheckUpdatesAsync();
    }

    partial void OnAutoInstallUpdatesChanged(bool value)
    {
        if (_settings.AutoInstallUpdates == value) return;
        _settings.AutoInstallUpdates = value;
        _store.Save(_settings);
        if (!value) _installPending = false;
    }

    [RelayCommand] private void AllowUpdateCheck() => UpdateCheckEnabled = true;

    [RelayCommand]
    private void DenyUpdateCheck()
    {
        ShowUpdateQuestion = false;
        _settings.UpdateCheck = false;
        _store.Save(_settings);
    }

    /// <summary>"Jetzt suchen": ausdrücklicher Wunsch, gilt auch ohne die tägliche Suche und zeigt übersprungene Versionen wieder an.</summary>
    [RelayCommand]
    private Task CheckForUpdatesAsync() => CheckUpdatesAsync(manual: true);

    /// <summary>Tägliche Suche – nur mit Zustimmung und höchstens einmal in 24 Stunden.</summary>
    private async Task AutoCheckUpdatesAsync()
    {
        if (PlatformHooks.IsMobile) return;
        if (_settings.UpdateCheck != true) return;
        if (_settings.LastUpdateCheck is { } last && DateTimeOffset.Now - last < UpdateInterval) return;
        await CheckUpdatesAsync(manual: false);
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (IsCheckingUpdates || IsInstallingUpdate) return;
        IsCheckingUpdates = true;
        if (manual) UpdateStatus = "Suche …";
        var install = false;
        try
        {
            var latest = await _updates.GetLatestAsync();
            _settings.LastUpdateCheck = DateTimeOffset.Now;
            _store.Save(_settings);

            if (latest is null || !UpdateChecker.IsNewer(latest.Version, UpdateChecker.CurrentVersion))
            {
                _latest = null;
                _installPending = false;
                UpdateAvailable = false;
                UpdateStatus = $"TelRem {UpdateChecker.CurrentVersion.ToString(3)} ist aktuell.";
                return;
            }

            _latest = latest;
            UpdateTitle = $"TelRem {latest.Version.ToString(3)} ist verfügbar";
            UpdateStatus = $"{UpdateTitle} (installiert: {UpdateChecker.CurrentVersion.ToString(3)}).";
            // Eine übersprungene Version meldet sich bei der täglichen Suche nicht wieder
            var wanted = manual || _settings.SkippedVersion != latest.Version.ToString();
            install = wanted && AutoInstallUpdates && CanSelfInstall(latest);
            UpdateAvailable = wanted && !install;
        }
        catch (UpdateException ex)
        {
            // Bei der stillen täglichen Suche nicht stören – morgen wird es erneut versucht
            if (manual) UpdateStatus = $"Suche nicht möglich: {ex.Message}";
        }
        finally { IsCheckingUpdates = false; }

        if (install)
        {
            _installPending = true;
            await InstallPendingUpdateAsync();
        }
    }

    /// <summary>Selbst installieren kann nur eine per Setup installierte App, und nur mit Prüfsumme von GitHub.</summary>
    private static bool CanSelfInstall(UpdateInfo update) => UpdateChecker.IsInstalled && update.CanInstall;

    /// <summary>Installiert ein wartendes Update, sobald kein Gespräch läuft (wird auch vom Zeitgeber aufgerufen).</summary>
    private async Task InstallPendingUpdateAsync()
    {
        if (!_installPending || _latest is null) return;
        if (InCall)
        {
            UpdateStatus = $"{UpdateTitle} – wird nach dem Gespräch installiert.";
            return;
        }
        _installPending = false;
        await InstallUpdateAsync(_latest);
    }

    /// <summary>Lädt das Setup, prüft es, startet es still und beendet die App; das Setup startet sie danach wieder.</summary>
    private async Task InstallUpdateAsync(UpdateInfo update)
    {
        if (IsInstallingUpdate) return;
        if (InCall)
        {
            Status = "Das Update wird nicht während eines Gesprächs installiert.";
            return;
        }
        IsInstallingUpdate = true;
        UpdateAvailable = false;
        UpdateProgress = 0;
        var name = $"TelRem {update.Version.ToString(3)}";
        UpdateProgressText = $"{name} wird geladen …";
        try
        {
            var progress = new Progress<double>(p =>
            {
                UpdateProgress = p;
                UpdateProgressText = $"{name} wird geladen … {p:P0}";
            });
            var setup = await _updates.DownloadSetupAsync(update, progress);
            if (InCall)
            {
                // Inzwischen wird telefoniert: nicht unterbrechen, später erneut versuchen
                _installPending = true;
                UpdateStatus = $"{UpdateTitle} – wird nach dem Gespräch installiert.";
                return;
            }
            UpdateProgress = 1;
            UpdateProgressText = $"{name} wird installiert – TelRem startet gleich neu.";
            UpdateStatus = UpdateProgressText;
            UpdateChecker.StartSetup(setup, background: IsWindowVisible?.Invoke() != true);
            ExitRequested?.Invoke();
        }
        catch (Exception ex) when (ex is UpdateException or System.ComponentModel.Win32Exception)
        {
            UpdateStatus = $"Update nicht möglich: {ex.Message}";
            Status = UpdateStatus;
            UpdateAvailable = true;   // der Hinweis bleibt, damit es erneut versucht werden kann
        }
        finally { IsInstallingUpdate = false; }
    }

    /// <summary>"Aktualisieren": installierte App aktualisiert sich selbst; sonst öffnet sich die Seite der Version im Browser.</summary>
    [RelayCommand]
    private async Task OpenUpdateAsync()
    {
        if (_latest is not { } latest) return;
        if (CanSelfInstall(latest))
        {
            await InstallUpdateAsync(latest);
            return;
        }
        if (UpdateChecker.IsInstalled && latest.SetupUrl is { } setup)
        {
            UpdateChecker.OpenInBrowser(setup);
            Status = "Der Download des Setups startet im Browser. Danach TelRem beenden und das Setup ausführen – deine Einstellungen bleiben erhalten.";
        }
        else
        {
            UpdateChecker.OpenInBrowser(latest.ReleaseUrl);
            Status = "Die Seite mit der neuen Version ist im Browser geöffnet.";
        }
        UpdateAvailable = false;
    }

    [RelayCommand]
    private void OpenReleaseNotes()
    {
        if (_latest is { } latest) UpdateChecker.OpenInBrowser(latest.ReleaseUrl);
    }

    /// <summary>Für jetzt ausblenden; bei der nächsten Suche erscheint der Hinweis wieder.</summary>
    [RelayCommand] private void UpdateLater() => UpdateAvailable = false;

    /// <summary>Diese Version nicht mehr von selbst melden.</summary>
    [RelayCommand]
    private void SkipUpdate()
    {
        if (_latest is { } latest)
        {
            _settings.SkippedVersion = latest.Version.ToString();
            _store.Save(_settings);
        }
        _installPending = false;
        UpdateAvailable = false;
    }
}
