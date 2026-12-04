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
    private CallInfo? _currentCall;
    private string _currentNumber = "";
    private string? _currentName;
    private DateTimeOffset? _connectedAt;
    private bool _rejected;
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
            AddHistory(CallDirection.Missed, number, LookupName(number) ?? call.RemoteName, 0, call.AccountId);
        });
        _callTimer.Tick += (_, _) => UpdateCallStatus();
        _profileTimer.Tick += async (_, _) => { await PollProfileAsync(); await PollCardDavAsync(); await SyncFritzBoxAsync(); };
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

    // ---- Laufender Anruf ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InCall), nameof(HasIncoming), nameof(IsCallActive), nameof(IsOnHold), nameof(ShowCallControls))]
    private CallState _callState = CallState.Idle;

    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private string _callTitle = "";
    [ObservableProperty] private string _callSubtitle = "";
    [ObservableProperty] private string _callInitials = "";
    [ObservableProperty] private string _callStatusText = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCallActions))]
    private bool _showKeypad;
    [ObservableProperty] private string _dtmfDigits = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCallActions))]
    private bool _isTransferring;
    [ObservableProperty] private string _transferTarget = "";
    /// <summary>Anzeige im Anruf-Fenster: Name bzw. Nummer des Anrufers.</summary>
    [ObservableProperty] private string _incomingCaller = "";

    public bool InCall => CallState is not (CallState.Idle or CallState.Ended);
    public bool HasIncoming => CallState == CallState.Incoming;
    /// <summary>Gespräch steht (verbunden oder gehalten) – Halten, Tastatur und Weiterleiten sind möglich.</summary>
    public bool IsCallActive => CallState is CallState.Connected or CallState.OnHold;
    public bool IsOnHold => CallState == CallState.OnHold;
    public bool ShowCallControls => InCall && !HasIncoming;
    /// <summary>Die vier Funktionstasten – ausgeblendet, solange Tonwahl oder Weiterleiten offen ist.</summary>
    public bool ShowCallActions => !ShowKeypad && !IsTransferring;

    // ---- Nicht stören ----
    [ObservableProperty] private bool _doNotDisturb;

    partial void OnDoNotDisturbChanged(bool value)
    {
        _engine.DoNotDisturb = value;
        if (_settings.DoNotDisturb == value) return;
        _settings.DoNotDisturb = value;
        _store.Save(_settings);
    }

    [RelayCommand] private void ToggleDoNotDisturb() => DoNotDisturb = !DoNotDisturb;

    // ---- Start mit Windows ----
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
        DoNotDisturb = _settings.DoNotDisturb;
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

    // ================================================================== Anrufsteuerung

    [RelayCommand]
    private void Call()
    {
        var target = Destination.Trim();
        if (target.Length == 0) return;
        if (SelectedAccount is null) { Status = "Kein Konto vorhanden – bitte in den Einstellungen anlegen."; return; }
        if (InCall) return;

        try
        {
            Status = "";
            _currentNumber = target;
            _currentName = LookupName(target);
            _currentCall = _engine.MakeCall(SelectedAccount.Config.Id, target);
            BeginCall(title: _currentName ?? target, subtitle: _currentName is null ? SelectedAccount.Label : target);
            CallState = CallState.Calling;
            UpdateCallStatus();
        }
        catch (Exception ex) { Status = Describe(ex); }
    }

    [RelayCommand]
    private void Answer() { if (_currentCall is { } c) Try(() => _engine.Answer(c.CallId)); }

    [RelayCommand]
    private void Hangup()
    {
        if (_currentCall is not { } c) return;
        if (HasIncoming) _rejected = true;
        Try(() => _engine.Hangup(c.CallId));
    }

    [RelayCommand]
    private void ToggleHold()
    {
        if (_currentCall is { } c && IsCallActive) Try(() => _engine.SetHold(c.CallId, !IsOnHold));
    }

    [RelayCommand]
    private void ToggleMute()
    {
        IsMuted = !IsMuted;
        Try(() => _engine.SetMute(IsMuted));
    }

    /// <summary>Wählfeld: im Gespräch als Tonwahl (DTMF) senden, sonst an die Nummer anhängen.</summary>
    [RelayCommand]
    private void Dial(string digit)
    {
        if (InCall)
        {
            if (_currentCall is not { } c || !IsCallActive) return;
            Try(() => _engine.SendDtmf(c.CallId, digit));
            DtmfDigits += digit;
        }
        else
        {
            Destination += digit;
        }
    }

    [RelayCommand]
    private void Backspace()
    {
        if (Destination.Length > 0) Destination = Destination[..^1];
    }

    [RelayCommand]
    private void ToggleKeypad()
    {
        ShowKeypad = !ShowKeypad;
        if (ShowKeypad) IsTransferring = false;
    }

    [RelayCommand]
    private void ToggleTransfer()
    {
        IsTransferring = !IsTransferring;
        if (IsTransferring) ShowKeypad = false;
    }

    [RelayCommand]
    private void Transfer()
    {
        var target = TransferTarget.Trim();
        if (target.Length == 0 || _currentCall is not { } c) return;
        Try(() =>
        {
            _engine.Transfer(c.CallId, target);
            Status = $"Gespräch wird an {target} übergeben …";
        });
    }

    private void BeginCall(string title, string subtitle)
    {
        CallTitle = title;
        CallSubtitle = subtitle;
        CallInitials = Initials(title);
        ShowKeypad = false;
        IsTransferring = false;
        DtmfDigits = "";
        TransferTarget = "";
        _connectedAt = null;
        _rejected = false;
    }

    private void UpdateCallStatus() => CallStatusText = CallState switch
    {
        CallState.Calling => "Wählt …",
        CallState.Ringing => "Klingelt …",
        CallState.Incoming => "Eingehender Anruf",
        CallState.OnHold => "Gehalten",
        CallState.Connected when _connectedAt is { } since => HistoryItem.FormatDuration((int)(DateTimeOffset.Now - since).TotalSeconds),
        _ => "",
    };

    /// <summary>"Erika Musterfrau" -> "EM"; Nummern -> "#"</summary>
    internal static string Initials(string text)
    {
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => char.IsLetter(w[0])).Take(2).ToList();
        return words.Count == 0 ? "#" : string.Concat(words.Select(w => char.ToUpperInvariant(w[0])));
    }

    /// <summary>"sip:0160123@fritz.box" -> "0160123"</summary>
    private static string FormatUri(string uri)
    {
        var s = uri.Trim();
        var open = s.LastIndexOf('<');
        if (open >= 0) s = s[(open + 1)..].TrimEnd('>');
        if (s.StartsWith("sips:", StringComparison.OrdinalIgnoreCase)) s = s[5..];
        else if (s.StartsWith("sip:", StringComparison.OrdinalIgnoreCase)) s = s[4..];
        var at = s.IndexOf('@');
        return at > 0 ? s[..at] : s;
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

    private void HandleCallState(CallStateChangedEventArgs e)
    {
        if (e.State == CallState.Incoming)
        {
            if (_currentCall is not null && _currentCall.CallId != e.Call.CallId)
            {
                // Bereits im Gespräch: zweiten Anruf abweisen (Anklopfen/Makeln gibt es noch nicht)
                Try(() => _engine.Hangup(e.Call.CallId));
                var busyNumber = FormatUri(e.Call.RemoteUri);
                AddHistory(CallDirection.Missed, busyNumber, LookupName(busyNumber) ?? e.Call.RemoteName, 0, e.Call.AccountId);
                return;
            }

            if (_currentCall is null)
            {
                _currentCall = e.Call;
                _currentNumber = FormatUri(e.Call.RemoteUri);
                // Eigener Telefonbucheintrag geht vor dem Namen, den die Gegenseite mitschickt
                _currentName = LookupName(_currentNumber) ?? e.Call.RemoteName;
                IncomingCaller = _currentName ?? _currentNumber;
                BeginCall(title: IncomingCaller, subtitle: _currentName is null ? "" : _currentNumber);
            }
        }

        if (_currentCall?.CallId != e.Call.CallId) return;

        if (e.State == CallState.Connected && _connectedAt is null)
        {
            _connectedAt = DateTimeOffset.Now;
            _callTimer.Start();
        }

        // Name der Gegenstelle ist bei ausgehenden Anrufen erst nach dem Abheben bekannt
        if (!e.Call.Incoming && _currentName is null && e.Call.RemoteName is { Length: > 0 } name && CallTitle != name)
        {
            _currentName = name;
            CallSubtitle = _currentNumber;
            CallTitle = name;
            CallInitials = Initials(name);
        }

        CallState = e.State;
        UpdateCallStatus();

        if (e.State != CallState.Ended) return;

        _callTimer.Stop();
        var seconds = _connectedAt is { } since ? (int)(DateTimeOffset.Now - since).TotalSeconds : 0;
        var direction = !e.Call.Incoming ? CallDirection.Outgoing
                      : _connectedAt is not null || _rejected ? CallDirection.Incoming
                      : CallDirection.Missed;
        AddHistory(direction, _currentNumber, _currentName, seconds, e.Call.AccountId);
        if (UsesBox(e.Call.AccountId))
        {
            // Die Box trägt das Gespräch erst nach dem Ende ein – kurz danach neu laden
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.UIThread.Post(() => _ = SyncFritzBoxAsync(force: true)));
        }
        _currentName = null;

        Status = e.Reason is null ? "" : $"Anruf beendet: {e.Reason}";
        _currentCall = null;
        _connectedAt = null;
        if (IsMuted)
        {
            IsMuted = false;
            Try(() => _engine.SetMute(false));
        }
        if (!e.Call.Incoming) Destination = "";
    }
}
