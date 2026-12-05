using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;
using TelRem.Client.Sip;
using TelRem.Shared;

namespace TelRem.Client.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private static readonly MediaPolicy DefaultMedia = new(["opus/48000", "G722/16000", "PCMA/8000", "PCMU/8000"]);
    // Standalone: kein STUN/ICE (wie MicroSIP) – Provider und lokale Anlagen lösen NAT serverseitig
    private static readonly NetworkConfig DefaultNetwork = new([]);
    private static readonly TimeSpan ProfilePollInterval = TimeSpan.FromMinutes(5);

    /// <summary>Eintrag in den Gerätelisten für "kein bestimmtes Gerät".</summary>
    public const string DefaultDevice = "Standard (Windows)";

    private readonly ISipEngine _engine;
    private readonly SettingsStore _store;
    private readonly HistoryStore _historyStore;
    private readonly ContactsStore _contactsStore;
    private readonly ControllerClient _controller;
    private readonly DispatcherTimer _callTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _profileTimer = new() { Interval = ProfilePollInterval };
    private ClientSettings _settings = new();
    private bool _loadingDevices;

    public MainViewModel(ISipEngine engine, SettingsStore store, HistoryStore historyStore, ContactsStore contactsStore, ControllerClient controller)
    {
        _contactsStore = contactsStore;
        _engine = engine;
        _store = store;
        _historyStore = historyStore;
        _controller = controller;
        _engine.RegistrationChanged += (_, e) => Dispatcher.UIThread.Post(() => HandleRegistration(e));
        _engine.CallStateChanged += (_, e) => Dispatcher.UIThread.Post(() => HandleCallState(e));
        _engine.IncomingRejected += (_, call) => Dispatcher.UIThread.Post(() =>
        {
            var number = FormatUri(call.RemoteUri);
            AddHistory(CallDirection.Missed, number, LookupName(number) ?? call.RemoteName, 0, call.AccountId, call.CalledNumber);
        });
        _callTimer.Tick += (_, _) => UpdateCallStatus();
        _profileTimer.Tick += async (_, _) => { await PollProfileAsync(); await PollCardDavAsync(); await SyncFritzBoxAsync(); await AutoCheckUpdatesAsync(); await InstallPendingUpdateAsync(); };
        Accounts.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HasNoAccounts)); RebuildHistoryFilters(); };
        History.CollectionChanged += (_, _) => { OnPropertyChanged(nameof(HistoryEmpty)); OnPropertyChanged(nameof(ShowClearHistory)); };
    }

    public static IReadOnlyList<DialKey> Keys { get; } =
    [
        new("1", ""), new("2", "ABC"), new("3", "DEF"),
        new("4", "GHI"), new("5", "JKL"), new("6", "MNO"),
        new("7", "PQRS"), new("8", "TUV"), new("9", "WXYZ"),
        new("*", ""), new("0", "+"), new("#", ""),
    ];

    public ObservableCollection<AccountItem> Accounts { get; } = [];
    public ObservableCollection<HistoryItem> History { get; } = [];
    public ObservableCollection<string> InputDevices { get; } = [];
    public ObservableCollection<string> OutputDevices { get; } = [];

    public string VersionText { get; } = $"TelRem {typeof(MainViewModel).Assembly.GetName().Version?.ToString(3)}";
    public string EngineName => _engine is SimulatedSipEngine ? "Simulation (keine echten Anrufe)" : "PJSIP";

    [ObservableProperty] private AccountItem? _selectedAccount;
    [ObservableProperty] private string _destination = "";
    [ObservableProperty] private string _status = "";

    // ---- Navigation ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDialerTab), nameof(IsContactsTab), nameof(IsHistoryTab), nameof(IsSettingsTab),
        nameof(ShowSettingsPage), nameof(ShowContactsPage))]
    private int _selectedTab;

    private const int TabDialer = 0, TabContacts = 1, TabHistory = 2, TabSettings = 3;

    public bool IsDialerTab => SelectedTab == TabDialer;
    public bool IsContactsTab => SelectedTab == TabContacts;
    public bool IsHistoryTab => SelectedTab == TabHistory;
    public bool IsSettingsTab => SelectedTab == TabSettings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMissedCalls))]
    private int _missedCalls;

    public bool HasMissedCalls => MissedCalls > 0;
    public bool HasNoAccounts => Accounts.Count == 0;
    public bool HistoryEmpty => History.Count == 0;

    // ---- Nicht stören ----
    public static IReadOnlyList<string> DndScopes { get; } = ["Alle Anrufe", "Nur externe Anrufe"];
    public static IReadOnlyList<int> InternalDigitOptions { get; } = [2, 3, 4, 5, 6];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TrayToolTip))]
    private bool _doNotDisturb;

    /// <summary>Für wen "Nicht stören" gilt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DndInfoText), nameof(DndTitle))]
    private string _dndScope = DndScopes[0];

    /// <summary>Anrufernummern mit höchstens so vielen Ziffern gelten als intern (Nebenstellen).</summary>
    [ObservableProperty] private int _internalDigits = 4;

    public string DndTitle => DndScope == DndScopes[1] ? "Nicht stören ist an – für externe Anrufe" : "Nicht stören ist an";
    public string DndInfoText => DndScope == DndScopes[1]
        ? "Externe Anrufer hören „besetzt“ und stehen im Verlauf. Interne Anrufe klingeln weiter."
        : "Anrufer hören „besetzt“, verpasste Anrufe stehen im Verlauf.";

    partial void OnDndScopeChanged(string value)
    {
        var externalOnly = value == DndScopes[1];
        _engine.DndExternalOnly = externalOnly;
        if (_settings.DndExternalOnly == externalOnly) return;
        _settings.DndExternalOnly = externalOnly;
        _store.Save(_settings);
    }

    partial void OnInternalDigitsChanged(int value)
    {
        _engine.InternalMaxDigits = value;
        if (_settings.InternalMaxDigits == value) return;
        _settings.InternalMaxDigits = value;
        _store.Save(_settings);
    }

    partial void OnDoNotDisturbChanged(bool value)
    {
        _engine.DoNotDisturb = value;
        if (_settings.DoNotDisturb == value) return;
        _settings.DoNotDisturb = value;
        _store.Save(_settings);
    }

    [RelayCommand] private void ToggleDoNotDisturb() => DoNotDisturb = !DoNotDisturb;

    // ---- Ausführliches Protokoll ----
    private bool _verboseLog;
    /// <summary>Wirkt ab dem nächsten Start der App (die Telefonie wird nur einmal eingerichtet).</summary>
    public bool VerboseLog
    {
        get => _verboseLog;
        set
        {
            if (!SetProperty(ref _verboseLog, value)) return;
            _settings.VerboseLog = value;
            _store.Save(_settings);
            Status = value ? "Ausführliches Protokoll ist ab dem nächsten Start von TelRem aktiv."
                           : "Ausführliches Protokoll ist ab dem nächsten Start von TelRem aus.";
        }
    }

    // ---- Start mit Windows ----
    /// <summary>Einstellungen, die es nur am PC gibt (Audiogeräte, Updates, Protokollordner).</summary>
    public bool IsDesktop => !PlatformHooks.IsMobile;
    public bool IsMobile => PlatformHooks.IsMobile;

    public bool CanAutoStart => AutoStart.IsSupported;
    [ObservableProperty] private bool _startWithWindows = AutoStart.IsEnabled;

    partial void OnStartWithWindowsChanged(bool value)
    {
        try { AutoStart.Set(value); }
        catch (Exception ex) { Status = $"Autostart konnte nicht geändert werden: {ex.Message}"; }
    }

    // ---- Darstellung ----
    public static IReadOnlyList<string> Themes { get; } = ["Wie Windows", "Hell", "Dunkel"];
    [ObservableProperty] private string _selectedTheme = Themes[0];
    /// <summary>Wird von der App gesetzt: wendet "System" / "Light" / "Dark" an.</summary>
    public Action<string>? ApplyTheme { get; set; }

    partial void OnSelectedThemeChanged(string value)
    {
        var theme = Themes.ToList().IndexOf(value) switch { 1 => "Light", 2 => "Dark", _ => "System" };
        ApplyTheme?.Invoke(theme);
        if (_settings.Theme == theme) return;
        _settings.Theme = theme;
        _store.Save(_settings);
    }

    // ---- Audiogeräte ----
    [ObservableProperty] private string _selectedInput = DefaultDevice;
    [ObservableProperty] private string _selectedOutput = DefaultDevice;
    [ObservableProperty] private string _selectedRing = DefaultDevice;

    // ---- Controller (Managed-Modus) ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoginForm), nameof(ShowControllerSession))]
    private bool _isManaged;

    /// <summary>Managed-Modus, aber die Sitzung ist abgelaufen – Passwort erneut nötig.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowLoginForm), nameof(ShowControllerSession))]
    private bool _needsLogin;

    [ObservableProperty] private string _controllerUrl = "";
    [ObservableProperty] private string _controllerUser = "";
    [ObservableProperty] private string _controllerPassword = "";
    [ObservableProperty] private string _controllerInfo = "";
    [ObservableProperty] private bool _isControllerBusy;
    /// <summary>Richtlinie des Controllers: dürfen eigene Konten angelegt werden?</summary>
    [ObservableProperty] private bool _canAddAccounts = true;

    public bool ShowLoginForm => !IsManaged || NeedsLogin;
    public bool ShowControllerSession => IsManaged && !NeedsLogin;

    // ---- Konto-Formular ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingAccount), nameof(ShowSettingsPage))]
    private AccountEditViewModel? _editingAccount;

    public bool IsEditingAccount => EditingAccount is not null;
    /// <summary>Die Einstellungsseite weicht dem Konto-Formular, damit verdeckte Felder nicht erreichbar bleiben.</summary>
    public bool ShowSettingsPage => IsSettingsTab && !IsEditingAccount;

    // ================================================================== Start

    public void Initialize()
    {
        _settings = _store.Load();
        _allHistory.AddRange(_historyStore.Load());
        RefreshHistory();
        _localContacts = _contactsStore.Load();

        SelectedTheme = Themes[_settings.Theme switch { "Light" => 1, "Dark" => 2, _ => 0 }];
        InternalDigits = InternalDigitOptions.Contains(_settings.InternalMaxDigits) ? _settings.InternalMaxDigits : 4;
        _engine.InternalMaxDigits = InternalDigits;
        DndScope = DndScopes[_settings.DndExternalOnly ? 1 : 0];
        _engine.DndExternalOnly = _settings.DndExternalOnly;
        DoNotDisturb = _settings.DoNotDisturb;
        CallWaitingEnabled = _settings.CallWaiting;
        _verboseLog = _settings.VerboseLog;
        OnPropertyChanged(nameof(VerboseLog));
        _engine.VerboseLog = _settings.VerboseLog;
        IsManaged = _settings.Mode == ClientMode.Managed;
        ControllerUrl = _settings.ControllerUrl ?? "";
        ControllerUser = _settings.ControllerUser ?? "";
        Try(() => _engine.SetAudioDevices(_settings.AudioInput, _settings.AudioOutput, _settings.AudioRing));

        if (IsManaged && _settings.CachedProfile is { } cached)
        {
            ApplyProfile(cached);
            ControllerInfo = SessionText();
            _ = ReconnectControllerAsync();
        }
        else
        {
            IsManaged = false;
            Try(() => _engine.Start(DefaultMedia, DefaultNetwork));
            LoadAccounts(_settings.LocalAccounts, []);
        }

        InitializeCardDav();
        InitializeUpdates();
        _ = SyncFritzBoxAsync();
        RebuildContacts();
        RefreshDevices();
        _profileTimer.Start();
    }

    /// <summary>Führt eine Engine-Aktion aus; Fehler erscheinen in der Statuszeile statt die App zu beenden.</summary>
    private void Try(Action action)
    {
        try { action(); }
        catch (Exception ex) { Status = Describe(ex); }
    }

    /// <summary>pjsua2-Fehler sind mehrzeilig ("Title/Code/Description/...") – nur die Beschreibung anzeigen.</summary>
    private static string Describe(Exception ex)
    {
        var line = ex.Message.Split('\n').FirstOrDefault(l => l.TrimStart().StartsWith("Description:"));
        return line is null ? ex.Message : line.Split(':', 2)[1].Trim();
    }

    // ================================================================== Navigation

    [RelayCommand] private void ClearStatus() => Status = "";
    [RelayCommand] private void ShowDialer() => SelectedTab = TabDialer;
    [RelayCommand] private void ShowHistory() => SelectedTab = TabHistory;
    [RelayCommand] private void ShowSettings() => SelectedTab = TabSettings;

    partial void OnSelectedTabChanged(int value)
    {
        if (value == TabHistory)
        {
            MissedCalls = 0;
            _ = SyncFritzBoxAsync(); // beim Öffnen des Verlaufs die Anrufliste der FritzBox auffrischen
        }
        if (value != TabSettings) EditingAccount = null; // Formulare gehören zu ihrer Seite
        if (value != TabContacts) EditingContact = null;
    }

    // ================================================================== Konten

    [RelayCommand]
    private void NewAccount() => EditingAccount = new AccountEditViewModel(null);


    [RelayCommand]
    private void EditAccount(AccountItem? item)
    {
        if (item is { IsLocal: true })
            EditingAccount = new AccountEditViewModel(item.Config, _settings.FritzBoxLogins.GetValueOrDefault(item.Config.Id));
    }

    [RelayCommand]
    private void CancelEditAccount() => EditingAccount = null;

    [RelayCommand]
    private void SaveAccount()
    {
        if (EditingAccount is not { } form || form.Build() is not { } account) return;

        var index = _settings.LocalAccounts.FindIndex(a => a.Id == account.Id);
        if (index >= 0) _settings.LocalAccounts[index] = account;
        else _settings.LocalAccounts.Add(account);
        SaveFritzBoxLogin(account.Id, form);
        _store.Save(_settings);

        if (Accounts.FirstOrDefault(a => a.Config.Id == account.Id) is { } existing)
        {
            existing.Config = account;
            Try(() => _engine.AddOrUpdateAccount(account));
        }
        else
        {
            AddAccount(account, isLocal: true);
        }

        EditingAccount = null;
        RefreshHistory(); // sofort ohne die alte Liste, falls der FritzBox-Zugang entfernt oder geändert wurde
        _ = SyncFritzBoxAsync(force: true);
    }

    [RelayCommand]
    private void AskRemoveAccount(AccountItem? item)
    {
        if (item is { IsLocal: true }) item.ConfirmingDelete = true;
    }

    [RelayCommand]
    private void CancelRemoveAccount(AccountItem? item)
    {
        if (item is not null) item.ConfirmingDelete = false;
    }

    [RelayCommand]
    private void RemoveAccount(AccountItem? item)
    {
        if (item is not { IsLocal: true }) return;

        _settings.LocalAccounts.RemoveAll(a => a.Id == item.Config.Id);
        ForgetFritzBox(item.Config.Id);
        _store.Save(_settings);
        Try(() => _engine.RemoveAccount(item.Config.Id));
        Accounts.Remove(item);
        if (SelectedAccount is null || SelectedAccount == item) SelectedAccount = Accounts.FirstOrDefault();
    }

    private void LoadAccounts(IEnumerable<SipAccountConfig> local, IEnumerable<SipAccountConfig> managed)
    {
        var previous = SelectedAccount?.Config.Id;
        foreach (var a in Accounts) Try(() => _engine.RemoveAccount(a.Config.Id));
        Accounts.Clear();
        foreach (var a in managed) AddAccount(a, isLocal: false);
        foreach (var a in local) AddAccount(a, isLocal: true);
        SelectedAccount = Accounts.FirstOrDefault(a => a.Config.Id == previous) ?? Accounts.FirstOrDefault();
    }

    private void AddAccount(SipAccountConfig account, bool isLocal)
    {
        var item = new AccountItem(account, isLocal);
        Accounts.Add(item);
        SelectedAccount ??= item;
        Try(() => _engine.AddOrUpdateAccount(account));
    }

    // ================================================================== Controller

    [RelayCommand]
    private async Task LoginAsync()
    {
        if (string.IsNullOrWhiteSpace(ControllerUrl) || string.IsNullOrWhiteSpace(ControllerUser)) return;
        if (!Uri.TryCreate(ControllerUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Status = "Die Controller-Adresse muss mit http:// oder https:// beginnen.";
            return;
        }

        IsControllerBusy = true;
        try
        {
            Status = "Verbinde mit Controller …";
            var login = await _controller.LoginAsync(ControllerUrl, ControllerUser.Trim(), ControllerPassword);
            ControllerPassword = "";
            var profile = await _controller.GetProfileAsync();

            _settings.Mode = ClientMode.Managed;
            _settings.ControllerUrl = ControllerUrl.Trim();
            _settings.ControllerUser = ControllerUser.Trim();
            SaveSession(login);
            _settings.CachedProfile = profile;
            _store.Save(_settings);

            IsManaged = true;
            NeedsLogin = false;
            ApplyProfile(profile);
            ControllerInfo = SessionText();
            Status = "";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Status = "Controller nicht erreichbar – Adresse und Netzwerk prüfen.";
        }
        catch (Exception ex) { Status = $"Anmeldung fehlgeschlagen: {ex.Message}"; }
        finally { IsControllerBusy = false; }
    }

    /// <summary>Abmelden und zurück in den Standalone-Modus.</summary>
    [RelayCommand]
    private void Logout()
    {
        _controller.Logout();
        _settings.Mode = ClientMode.Standalone;
        _settings.CachedProfile = null;
        _settings.ControllerRefreshToken = null;
        _store.Save(_settings);

        IsManaged = false;
        NeedsLogin = false;
        CanAddAccounts = true;
        Try(() => _engine.Start(DefaultMedia, DefaultNetwork));
        LoadAccounts(_settings.LocalAccounts, []);
        RebuildContacts();
        Status = "Vom Controller abgemeldet.";
    }

    [RelayCommand]
    private async Task RefreshProfileAsync()
    {
        IsControllerBusy = true;
        try
        {
            Status = await SyncProfileAsync() ? "Profil aktualisiert." : "Profil ist aktuell.";
        }
        catch (UnauthorizedAccessException) { await ReconnectControllerAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            Status = "Controller nicht erreichbar.";
        }
        finally { IsControllerBusy = false; }
    }

    /// <summary>Nach dem Start bzw. abgelaufenem Zugriffstoken: mit dem gespeicherten Refresh-Token neu anmelden.</summary>
    private async Task ReconnectControllerAsync()
    {
        if (_settings.ControllerUrl is not { } url || _settings.ControllerRefreshToken is not { } token)
        {
            NeedsLogin = true;
            Status = "Bitte am Controller anmelden – es wird das gespeicherte Profil verwendet.";
            return;
        }

        try
        {
            SaveSession(await _controller.RefreshAsync(url, token));
            _store.Save(_settings);
            NeedsLogin = false;
            ControllerInfo = SessionText();
            await SyncProfileAsync();
        }
        catch (UnauthorizedAccessException)
        {
            _settings.ControllerRefreshToken = null;
            _store.Save(_settings);
            NeedsLogin = true;
            Status = "Die Anmeldung am Controller ist abgelaufen – bitte neu anmelden.";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            Status = "Controller nicht erreichbar – es wird das gespeicherte Profil verwendet.";
        }
    }

    /// <summary>Holt das Profil; übernimmt es nur bei Änderungen und nie während eines Gesprächs. true = übernommen.</summary>
    private async Task<bool> SyncProfileAsync()
    {
        var profile = await _controller.GetProfileAsync();
        if (Serialize(profile) == Serialize(_settings.CachedProfile) || InCall) return false;

        _settings.CachedProfile = profile;
        _store.Save(_settings);
        ApplyProfile(profile);
        return true;

        static string Serialize(ProvisioningProfile? p) => JsonSerializer.Serialize(p);
    }

    private async Task PollProfileAsync()
    {
        if (!IsManaged || NeedsLogin || IsControllerBusy) return;
        try { await SyncProfileAsync(); }
        catch (UnauthorizedAccessException) { await ReconnectControllerAsync(); }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // Controller gerade nicht erreichbar: mit dem bisherigen Profil weiterarbeiten
        }
    }

    private void SaveSession(LoginResponse login)
    {
        _settings.ControllerDisplayName = login.DisplayName;
        if (login.RefreshToken is not null) _settings.ControllerRefreshToken = login.RefreshToken;
    }

    private string SessionText() =>
        $"Angemeldet als {_settings.ControllerDisplayName ?? _settings.ControllerUser}";

    private void ApplyProfile(ProvisioningProfile profile)
    {
        CanAddAccounts = profile.Policy.AllowLocalAccounts;
        Try(() => _engine.Start(profile.Media, profile.Network));
        LoadAccounts(profile.Policy.AllowLocalAccounts ? _settings.LocalAccounts : [], profile.Accounts);
        RebuildContacts();
    }

    // ================================================================== Audiogeräte

    partial void OnSelectedInputChanged(string value) => SaveAudioDevices();
    partial void OnSelectedOutputChanged(string value) => SaveAudioDevices();
    partial void OnSelectedRingChanged(string value) => SaveAudioDevices();

    private void SaveAudioDevices()
    {
        if (_loadingDevices) return;
        static string? Name(string? selected) => selected is null or DefaultDevice ? null : selected;
        _settings.AudioInput = Name(SelectedInput);
        _settings.AudioOutput = Name(SelectedOutput);
        _settings.AudioRing = Name(SelectedRing);
        _store.Save(_settings);
        Try(() => _engine.SetAudioDevices(_settings.AudioInput, _settings.AudioOutput, _settings.AudioRing));
    }

    /// <summary>Liest die Geräteliste neu ein (z. B. nach dem Einstecken eines Headsets).</summary>
    [RelayCommand]
    private void RefreshDevices()
    {
        IReadOnlyList<AudioDevice> devices = [];
        Try(() => devices = _engine.GetAudioDevices());

        _loadingDevices = true;
        try
        {
            Fill(InputDevices, devices.Where(d => d.IsInput));
            Fill(OutputDevices, devices.Where(d => d.IsOutput));
            // Erst leeren, dann setzen: die Auswahlfelder haben beim Neuaufbau der Listen ihre Auswahl verloren
            // und übernehmen einen unveränderten Wert sonst nicht.
            SelectedInput = SelectedOutput = SelectedRing = null!;
            // Gespeichertes Gerät gerade nicht angeschlossen -> Standard anzeigen, Einstellung aber behalten
            SelectedInput = Pick(InputDevices, _settings.AudioInput);
            SelectedOutput = Pick(OutputDevices, _settings.AudioOutput);
            SelectedRing = Pick(OutputDevices, _settings.AudioRing);
        }
        finally { _loadingDevices = false; }

        static void Fill(ObservableCollection<string> target, IEnumerable<AudioDevice> source)
        {
            target.Clear();
            target.Add(DefaultDevice);
            foreach (var name in source.Select(d => d.Name).Distinct()) target.Add(name);
        }
        static string Pick(ObservableCollection<string> list, string? saved) =>
            saved is not null && list.Contains(saved) ? saved : DefaultDevice;
    }

    [RelayCommand]
    private void OpenLogFolder()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelRem");
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    // ================================================================== Engine-Events

    private void HandleRegistration(RegistrationChangedEventArgs e)
    {
        var item = Accounts.FirstOrDefault(a => a.Config.Id == e.AccountId);
        if (item is null) return;
        item.Reason = e.Reason;
        item.State = e.State;
        if (e.State == RegistrationState.Failed)
            Status = $"{item.Label}: Anmeldung fehlgeschlagen ({e.Reason})";
    }
}
