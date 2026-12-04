using TelRem.Shared;

namespace TelRem.Client.Sip;

/// <summary>
/// Engine ohne echtes SIP: simuliert Registrierung und Anrufe, damit sich die Oberfläche ohne
/// Telefonanlage entwickeln und testen lässt. Die Zielnummer "*1" löst einen eingehenden Anruf aus,
/// "*2" einen, bei dem der Anrufer nach wenigen Sekunden wieder auflegt (verpasster Anruf).
/// </summary>
public sealed class SimulatedSipEngine : ISipEngine
{
    /// <summary>Diese Nummer wählen, um nach kurzer Zeit einen eingehenden Anruf zu bekommen.</summary>
    public const string IncomingTestNumber = "*1";
    public const string MissedTestNumber = "*2";

    private readonly Dictionary<Guid, SipAccountConfig> _accounts = [];
    private readonly Dictionary<int, CallInfo> _calls = [];
    private int _nextCallId = 1;

    public event EventHandler<RegistrationChangedEventArgs>? RegistrationChanged;
    public event EventHandler<CallStateChangedEventArgs>? CallStateChanged;
    public event EventHandler<CallInfo>? IncomingRejected;

    public bool DoNotDisturb { get; set; }

    public void Start(MediaPolicy media, NetworkConfig network) { }

    public void AddOrUpdateAccount(SipAccountConfig account)
    {
        _accounts[account.Id] = account;
        RegistrationChanged?.Invoke(this, new(account.Id, RegistrationState.Registering, null));
        _ = Task.Delay(500).ContinueWith(_ =>
            RegistrationChanged?.Invoke(this, new(account.Id, RegistrationState.Registered, "simuliert")));
    }

    public void RemoveAccount(Guid accountId)
    {
        if (_accounts.Remove(accountId))
            RegistrationChanged?.Invoke(this, new(accountId, RegistrationState.Unregistered, null));
    }

    public CallInfo MakeCall(Guid accountId, string destination)
    {
        if (!_accounts.TryGetValue(accountId, out var account))
            throw new InvalidOperationException("Unbekanntes Konto.");

        if (destination is IncomingTestNumber or MissedTestNumber)
        {
            var incoming = new CallInfo(_nextCallId++, accountId, "\"Erika Musterfrau\" <sip:030123456@example.com>", "Erika Musterfrau", Incoming: true);
            if (DoNotDisturb)
            {
                _ = Task.Delay(1500).ContinueWith(_ => IncomingRejected?.Invoke(this, incoming));
                throw new InvalidOperationException("Simulation: Anruf wird wegen 'Nicht stören' abgewiesen …");
            }
            _calls[incoming.CallId] = incoming;
            _ = Task.Delay(1500).ContinueWith(_ => { if (_calls.ContainsKey(incoming.CallId)) Raise(incoming, CallState.Incoming); });
            if (destination == MissedTestNumber)
                _ = Task.Delay(4500).ContinueWith(_ => Hangup(incoming.CallId));
            throw new InvalidOperationException("Simulation: eingehender Anruf folgt …");
        }

        var uri = destination.Contains('@') ? destination : $"sip:{destination}@{account.Domain}";
        var call = new CallInfo(_nextCallId++, accountId, uri, null, Incoming: false);
        _calls[call.CallId] = call;

        Raise(call, CallState.Calling);
        _ = Task.Delay(800).ContinueWith(_ => { if (_calls.ContainsKey(call.CallId)) Raise(call, CallState.Ringing); });
        _ = Task.Delay(2500).ContinueWith(_ => { if (_calls.ContainsKey(call.CallId)) Raise(call, CallState.Connected); });
        return call;
    }

    public void Answer(int callId) { if (_calls.TryGetValue(callId, out var c)) Raise(c, CallState.Connected); }

    public void Hangup(int callId)
    {
        if (_calls.Remove(callId, out var c)) Raise(c, CallState.Ended);
    }

    public void SetHold(int callId, bool hold)
    {
        if (_calls.TryGetValue(callId, out var c)) Raise(c, hold ? CallState.OnHold : CallState.Connected);
    }

    public void SetMute(bool mute) { }

    public void SendDtmf(int callId, string digits) { }

    public void Transfer(int callId, string destination) => Hangup(callId);

    public IReadOnlyList<AudioDevice> GetAudioDevices() =>
    [
        new("Headset (simuliert)", IsInput: true, IsOutput: true),
        new("Lautsprecher (simuliert)", IsInput: false, IsOutput: true),
    ];

    public void SetAudioDevices(string? capture, string? playback, string? ring) { }

    public void Dispose()
    {
        foreach (var id in _calls.Keys.ToList()) Hangup(id);
    }

    private void Raise(CallInfo call, CallState state) => CallStateChanged?.Invoke(this, new(call, state));
}
