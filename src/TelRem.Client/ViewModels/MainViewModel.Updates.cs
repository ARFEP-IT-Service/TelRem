using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;

namespace TelRem.Client.ViewModels;

// Update-Hinweis: nur prüfen und anzeigen. TelRem lädt nichts herunter und startet kein Setup.
public sealed partial class MainViewModel
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromHours(24);

    private readonly UpdateChecker _updates = new();
    private UpdateInfo? _latest;

    /// <summary>Einmal täglich bei GitHub nachsehen (nur mit Zustimmung des Benutzers).</summary>
    [ObservableProperty] private bool _updateCheckEnabled;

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

    public string TrayToolTip => (DoNotDisturb, UpdateAvailable) switch
    {
        (true, true) => "TelRem – Nicht stören · Update verfügbar",
        (true, false) => "TelRem – Nicht stören",
        (false, true) => "TelRem – Update verfügbar",
        _ => "TelRem",
    };

    private void InitializeUpdates()
    {
        UpdateCheckEnabled = _settings.UpdateCheck == true;
        ShowUpdateQuestion = _settings.UpdateCheck is null;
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
        if (_settings.UpdateCheck != true) return;
        if (_settings.LastUpdateCheck is { } last && DateTimeOffset.Now - last < UpdateInterval) return;
        await CheckUpdatesAsync(manual: false);
    }

    private async Task CheckUpdatesAsync(bool manual)
    {
        if (IsCheckingUpdates) return;
        IsCheckingUpdates = true;
        if (manual) UpdateStatus = "Suche …";
        try
        {
            var latest = await _updates.GetLatestAsync();
            _settings.LastUpdateCheck = DateTimeOffset.Now;
            _store.Save(_settings);

            if (latest is null || !UpdateChecker.IsNewer(latest.Version, UpdateChecker.CurrentVersion))
            {
                _latest = null;
                UpdateAvailable = false;
                UpdateStatus = $"TelRem {UpdateChecker.CurrentVersion.ToString(3)} ist aktuell.";
                return;
            }

            _latest = latest;
            UpdateTitle = $"TelRem {latest.Version.ToString(3)} ist verfügbar";
            UpdateStatus = $"{UpdateTitle} (installiert: {UpdateChecker.CurrentVersion.ToString(3)}).";
            // Eine übersprungene Version meldet sich bei der täglichen Suche nicht wieder
            UpdateAvailable = manual || _settings.SkippedVersion != latest.Version.ToString();
        }
        catch (UpdateException ex)
        {
            // Bei der stillen täglichen Suche nicht stören – morgen wird es erneut versucht
            if (manual) UpdateStatus = $"Suche nicht möglich: {ex.Message}";
        }
        finally { IsCheckingUpdates = false; }
    }

    /// <summary>Öffnet den Download im Browser; installiert wird vom Benutzer, nicht von der App.</summary>
    [RelayCommand]
    private void OpenUpdate()
    {
        if (_latest is not { } latest) return;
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
        UpdateAvailable = false;
    }
}
