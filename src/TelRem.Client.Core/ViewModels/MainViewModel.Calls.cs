using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TelRem.Client.Services;
using TelRem.Client.Sip;

namespace TelRem.Client.ViewModels;

// Anrufsteuerung: ein Gespräch im Vordergrund, dazu höchstens ein zweites (anklopfend oder gehalten)
public sealed partial class MainViewModel
{
    /// <summary>Ein Anruf aus Sicht der Oberfläche, vom ersten Klingeln bis zum Eintrag im Verlauf.</summary>
    private sealed class CallSession(CallInfo info, string number, string? name)
    {
        public CallInfo Info { get; } = info;
        public string Number { get; } = number;
        public string? Name { get; set; } = name;
        public CallState State { get; set; } = info.Incoming ? CallState.Incoming : CallState.Calling;
        public DateTimeOffset? ConnectedAt { get; set; }
        /// <summary>Vom Benutzer abgelehnt – zählt im Verlauf nicht als verpasst.</summary>
        public bool Rejected { get; set; }
        public string Title => Name ?? Number;
        /// <summary>"für Hotline (0551…)" – auf welche der eigenen Nummern der Anruf kam; leer, wenn unbekannt.</summary>
        public string CalledText { get; init; } = "";
        public bool IsRinging => Info.Incoming && State == CallState.Incoming;
    }

    /// <summary>Das angezeigte Gespräch.</summary>
    private CallSession? _primary;
    /// <summary>Zweiter Anruf: klopft an (klingelt) oder wird gehalten.</summary>
    private CallSession? _secondary;

    // ---- Angezeigtes Gespräch ----
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(InCall), nameof(HasIncoming), nameof(IsCallActive), nameof(IsOnHold), nameof(ShowCallControls),
        nameof(HasRinging), nameof(RingingCaller), nameof(RingingInitials), nameof(CanConsult))]
    private CallState _callState = CallState.Idle;

    [ObservableProperty] private bool _isMuted;
    [ObservableProperty] private string _callTitle = "";
    [ObservableProperty] private string _callSubtitle = "";
    [ObservableProperty] private string _callInitials = "";
    [ObservableProperty] private string _callStatusText = "";
    /// <summary>Auf welche eigene Rufnummer der angezeigte Anruf kam ("für …"); leer, wenn unbekannt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RingingLine))]
    private string _calledInfo = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCallActions))]
    private bool _showKeypad;
    [ObservableProperty] private string _dtmfDigits = "";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCallActions))]
    private bool _isTransferring;
    [ObservableProperty] private string _transferTarget = "";
    /// <summary>Name bzw. Nummer des Anrufers, wenn das angezeigte Gespräch gerade klingelt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RingingCaller), nameof(RingingInitials))]
    private string _incomingCaller = "";

    public bool InCall => CallState is not (CallState.Idle or CallState.Ended);
    public bool HasIncoming => CallState == CallState.Incoming;
    /// <summary>Gespräch steht (verbunden oder gehalten) – Halten, Tastatur und Weiterleiten sind möglich.</summary>
    public bool IsCallActive => CallState is CallState.Connected or CallState.OnHold;
    public bool IsOnHold => CallState == CallState.OnHold;
    public bool ShowCallControls => InCall && !HasIncoming;
    /// <summary>Die vier Funktionstasten – ausgeblendet, solange Tonwahl oder Weiterleiten offen ist.</summary>
    public bool ShowCallActions => !ShowKeypad && !IsTransferring;

    // ---- Zweiter Anruf ----
    /// <summary>Während eines Gesprächs klopft ein weiterer Anrufer an.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRinging), nameof(RingingCaller), nameof(RingingInitials), nameof(CanConsult), nameof(RingingLine))]
    private bool _hasWaitingCall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RingingCaller), nameof(RingingInitials))]
    private string _waitingCaller = "";

    /// <summary>Ein zweites Gespräch wird gehalten (Makeln möglich).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanConsult))]
    private bool _hasOtherCall;

    [ObservableProperty] private string _otherCallTitle = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RingingLine))]
    private string _waitingCalledInfo = "";

    /// <summary>Zweite Zeile im kleinen Anruf-Fenster.</summary>
    public string RingingLine
    {
        get
        {
            var called = HasWaitingCall ? WaitingCalledInfo : CalledInfo;
            return called.Length == 0 ? "Eingehender Anruf" : $"Eingehender Anruf {called}";
        }
    }

    /// <summary>Irgendein Anruf klingelt gerade – der einzige oder ein anklopfender. Dafür gibt es das kleine Anruf-Fenster.</summary>
    public bool HasRinging => HasIncoming || HasWaitingCall;
    public string RingingCaller => HasWaitingCall ? WaitingCaller : IncomingCaller;
    public string RingingInitials => Initials(RingingCaller);
    /// <summary>Rückfrage (zweiter Anruf) ist möglich, solange noch kein zweiter Anruf besteht.</summary>
    public bool CanConsult => IsCallActive && _secondary is null;

    // ---- Anklopfen ein/aus ----
    [ObservableProperty] private bool _callWaitingEnabled = true;

    partial void OnCallWaitingEnabledChanged(bool value)
    {
        if (_settings.CallWaiting == value) return;
        _settings.CallWaiting = value;
        _store.Save(_settings);
    }

    // ================================================================== Befehle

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
            var info = _engine.MakeCall(SelectedAccount.Config.Id, target);
            _primary = new CallSession(info, target, LookupName(target));
            ShowPrimary(resetPanels: true);
        }
        catch (Exception ex) { Status = Describe(ex); }
    }

    [RelayCommand]
    private void Answer()
    {
        if (_primary is { IsRinging: true } call) Try(() => _engine.Answer(call.Info.CallId));
    }

    /// <summary>Auflegen bzw. – solange es klingelt – ablehnen.</summary>
    [RelayCommand]
    private void Hangup()
    {
        if (_primary is not { } call) return;
        if (call.IsRinging) call.Rejected = true;
        Try(() => _engine.Hangup(call.Info.CallId));
    }

    [RelayCommand]
    private void ToggleHold()
    {
        if (_primary is { } call && IsCallActive) Try(() => _engine.SetHold(call.Info.CallId, !IsOnHold));
    }

    /// <summary>Handy: Gespräch über den Lautsprecher statt über den Hörer.</summary>
    [ObservableProperty] private bool _isSpeakerOn;

    [RelayCommand]
    private void ToggleSpeaker()
    {
        IsSpeakerOn = !IsSpeakerOn;
        PlatformHooks.SetSpeaker?.Invoke(IsSpeakerOn);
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
            if (_primary is not { } call || !IsCallActive) return;
            Try(() => _engine.SendDtmf(call.Info.CallId, digit));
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

    /// <summary>Gespräch ohne Rückfrage an die eingegebene Nummer übergeben.</summary>
    [RelayCommand]
    private void Transfer()
    {
        var target = TransferTarget.Trim();
        if (target.Length == 0 || _primary is not { } call) return;
        Try(() =>
        {
            _engine.Transfer(call.Info.CallId, target);
            Status = $"Gespräch wird an {target} übergeben …";
        });
    }

    /// <summary>Rückfrage: das laufende Gespräch halten und die eingegebene Nummer anrufen.</summary>
    [RelayCommand]
    private void Consult()
    {
        var target = TransferTarget.Trim();
        if (target.Length == 0 || _primary is not { } current || !CanConsult) return;

        var wasOnHold = IsOnHold;
        try
        {
            if (!wasOnHold) _engine.SetHold(current.Info.CallId, true);
            var info = _engine.MakeCall(current.Info.AccountId, target);
            _secondary = current;
            _primary = new CallSession(info, target, LookupName(target));
            ShowPrimary(resetPanels: true);
            UpdateSecondary();
        }
        catch (Exception ex)
        {
            // Zweiter Anruf kam nicht zustande: zurück zum ersten Gespräch
            if (!wasOnHold) Try(() => _engine.SetHold(current.Info.CallId, false));
            Status = Describe(ex);
        }
    }

    /// <summary>Anklopfenden Anruf annehmen; das laufende Gespräch wird dabei gehalten.</summary>
    [RelayCommand]
    private void AnswerWaiting()
    {
        if (_primary is not { } current || _secondary is not { IsRinging: true } waiting) return;
        Try(() =>
        {
            if (current.State == CallState.Connected) _engine.SetHold(current.Info.CallId, true);
            _engine.Answer(waiting.Info.CallId);
            (_primary, _secondary) = (waiting, current);
            ShowPrimary(resetPanels: true);
            UpdateSecondary();
        });
    }

    [RelayCommand]
    private void RejectWaiting()
    {
        if (_secondary is not { IsRinging: true } waiting) return;
        waiting.Rejected = true;
        Try(() => _engine.Hangup(waiting.Info.CallId));
    }

    /// <summary>Für das kleine Anruf-Fenster: nimmt an, was gerade klingelt.</summary>
    [RelayCommand]
    private void AnswerRinging()
    {
        if (HasWaitingCall) AnswerWaiting(); else Answer();
    }

    [RelayCommand]
    private void RejectRinging()
    {
        if (HasWaitingCall) RejectWaiting(); else Hangup();
    }

    /// <summary>Makeln: zwischen dem angezeigten und dem gehaltenen Gespräch wechseln.</summary>
    [RelayCommand]
    private void SwapCalls()
    {
        if (_primary is not { } current || _secondary is not { IsRinging: false } other) return;
        Try(() =>
        {
            if (current.State == CallState.Connected) _engine.SetHold(current.Info.CallId, true);
            _engine.SetHold(other.Info.CallId, false);
            (_primary, _secondary) = (other, current);
            ShowPrimary(resetPanels: true);
            UpdateSecondary();
        });
    }

    /// <summary>Die beiden Gesprächspartner miteinander verbinden und selbst aus beiden Gesprächen ausscheiden.</summary>
    [RelayCommand]
    private void JoinCalls()
    {
        if (_primary is not { } current || _secondary is not { IsRinging: false } other) return;
        Try(() =>
        {
            _engine.TransferToCall(other.Info.CallId, current.Info.CallId);
            Status = $"{other.Title} und {current.Title} werden verbunden …";
        });
    }

    // ================================================================== Anzeige

    /// <summary>Überträgt das Vordergrund-Gespräch in die gebundenen Eigenschaften.</summary>
    private void ShowPrimary(bool resetPanels)
    {
        if (_primary is not { } call) return;

        CallTitle = call.Title;
        CallSubtitle = call.Name is not null ? call.Number
                     : call.Info.Incoming ? ""
                     : Accounts.FirstOrDefault(a => a.Config.Id == call.Info.AccountId)?.Label ?? "";
        CallInitials = Initials(call.Title);
        CalledInfo = call.CalledText;
        if (call.IsRinging) IncomingCaller = call.Title;
        if (resetPanels)
        {
            ShowKeypad = false;
            IsTransferring = false;
            DtmfDigits = "";
            TransferTarget = "";
        }

        CallState = call.State;
        if (call.ConnectedAt is not null) _callTimer.Start();
        UpdateCallStatus();
    }

    private void UpdateSecondary()
    {
        HasWaitingCall = _secondary is { IsRinging: true };
        WaitingCaller = HasWaitingCall ? _secondary!.Title : "";
        WaitingCalledInfo = HasWaitingCall ? _secondary!.CalledText : "";
        HasOtherCall = _secondary is { IsRinging: false };
        OtherCallTitle = HasOtherCall ? _secondary!.Title : "";
        OnPropertyChanged(nameof(CanConsult));
    }

    private void UpdateCallStatus() => CallStatusText = CallState switch
    {
        CallState.Calling => "Wählt …",
        CallState.Ringing => "Klingelt …",
        CallState.Incoming => "Eingehender Anruf",
        CallState.OnHold => "Gehalten",
        CallState.Connected when _primary?.ConnectedAt is { } since => HistoryItem.FormatDuration((int)(DateTimeOffset.Now - since).TotalSeconds),
        _ => "",
    };

    /// <summary>
    /// "für 0551987654" bzw. "für Hotline (0551987654)", wenn es für die eigene Nummer einen Kontakt gibt –
    /// so lassen sich die Rufnummern eines Kontos benennen.
    /// </summary>
    private string DescribeCalled(string? calledNumber)
    {
        if (string.IsNullOrWhiteSpace(calledNumber)) return "";
        return LookupName(calledNumber) is { } name ? $"für {name} ({calledNumber})" : $"für {calledNumber}";
    }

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

    // ================================================================== Ereignisse der Engine

    private void HandleCallState(CallStateChangedEventArgs e)
    {
        var session = _primary?.Info.CallId == e.Call.CallId ? _primary
                    : _secondary?.Info.CallId == e.Call.CallId ? _secondary
                    : null;

        if (session is null)
        {
            if (e.State != CallState.Incoming) return; // Ereignis zu einem bereits abgeschlossenen Anruf

            var number = FormatUri(e.Call.RemoteUri);
            // Eigener Telefonbucheintrag geht vor dem Namen, den die Gegenseite mitschickt
            session = new CallSession(e.Call, number, LookupName(number) ?? e.Call.RemoteName) { CalledText = DescribeCalled(e.Call.CalledNumber) };

            if (_primary is null)
            {
                _primary = session;
                ShowPrimary(resetPanels: true);
                return;
            }

            // Zweiter Anruf: anklopfen lassen, wenn erlaubt und noch Platz ist – sonst "besetzt"
            if (CallWaitingEnabled && _secondary is null && !_primary.IsRinging)
            {
                _secondary = session;
                UpdateSecondary();
                return;
            }

            Try(() => _engine.Hangup(e.Call.CallId));
            AddHistory(CallDirection.Missed, session.Number, session.Name, 0, e.Call.AccountId, e.Call.CalledNumber);
            return;
        }

        session.State = e.State;
        if (e.State == CallState.Connected && session.ConnectedAt is null)
            session.ConnectedAt = DateTimeOffset.Now;
        // Name der Gegenstelle ist bei ausgehenden Anrufen erst nach dem Abheben bekannt
        if (!e.Call.Incoming && session.Name is null && e.Call.RemoteName is { Length: > 0 } name)
            session.Name = name;

        if (e.State == CallState.Ended)
        {
            EndSession(session, e.Reason);
            return;
        }

        if (session == _primary) ShowPrimary(resetPanels: false);
        else UpdateSecondary();
    }

    private void EndSession(CallSession session, string? reason)
    {
        var seconds = session.ConnectedAt is { } since ? (int)(DateTimeOffset.Now - since).TotalSeconds : 0;
        var direction = !session.Info.Incoming ? CallDirection.Outgoing
                      : session.ConnectedAt is not null || session.Rejected ? CallDirection.Incoming
                      : CallDirection.Missed;
        AddHistory(direction, session.Number, session.Name, seconds, session.Info.AccountId, session.Info.CalledNumber);
        if (UsesBox(session.Info.AccountId))
        {
            // Die Box trägt das Gespräch erst nach dem Ende ein – kurz danach neu laden
            _ = Task.Delay(3000).ContinueWith(_ => Dispatcher.UIThread.Post(() => _ = SyncFritzBoxAsync(force: true)));
        }
        if (reason is not null) Status = $"Anruf beendet: {reason}";

        if (session == _secondary)
        {
            _secondary = null;
            UpdateSecondary();
            return;
        }

        // Das angezeigte Gespräch ist vorbei: das zweite rückt nach (es bleibt gehalten bzw. klingelt weiter)
        if (_secondary is { } next)
        {
            _primary = next;
            _secondary = null;
            UpdateSecondary();
            ShowPrimary(resetPanels: true);
            return;
        }

        _primary = null;
        _callTimer.Stop();
        CallState = CallState.Ended;
        UpdateCallStatus();
        if (reason is null) Status = "";
        if (IsSpeakerOn)
        {
            IsSpeakerOn = false;
            PlatformHooks.SetSpeaker?.Invoke(false);
        }
        if (IsMuted)
        {
            IsMuted = false;
            Try(() => _engine.SetMute(false));
        }
        if (!session.Info.Incoming) Destination = "";
    }
}
