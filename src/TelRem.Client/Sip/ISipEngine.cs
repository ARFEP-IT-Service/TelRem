using TelRem.Shared;

namespace TelRem.Client.Sip;

public enum RegistrationState { Unregistered, Registering, Registered, Failed }

public enum CallState { Idle, Calling, Ringing, Incoming, Connected, OnHold, Ended }

public sealed record CallInfo(int CallId, Guid AccountId, string RemoteUri, string? RemoteName, bool Incoming);

/// <summary>Audiogerät, wie es die Engine meldet. Der Name dient als stabiler Schlüssel für die Einstellungen.</summary>
public sealed record AudioDevice(string Name, bool IsInput, bool IsOutput);

public sealed class RegistrationChangedEventArgs(Guid accountId, RegistrationState state, string? reason) : EventArgs
{
    public Guid AccountId { get; } = accountId;
    public RegistrationState State { get; } = state;
    public string? Reason { get; } = reason;
}

public sealed class CallStateChangedEventArgs(CallInfo call, CallState state, string? reason = null) : EventArgs
{
    public CallInfo Call { get; } = call;
    public CallState State { get; } = state;
    /// <summary>Bei <see cref="CallState.Ended"/>: Fehlergrund (z. B. "486 Busy Here"), sonst null.</summary>
    public string? Reason { get; } = reason;
}

/// <summary>
/// Abstraktion über die SIP-/Medien-Engine. Produktiv-Implementierung: PJSIP (pjsua2).
/// Events können auf einem Hintergrund-Thread ausgelöst werden.
/// </summary>
public interface ISipEngine : IDisposable
{
    event EventHandler<RegistrationChangedEventArgs>? RegistrationChanged;
    event EventHandler<CallStateChangedEventArgs>? CallStateChanged;

    /// <summary>Initialisiert die Engine. Erneuter Aufruf übernimmt geänderte Medien-/Netzwerkeinstellungen.</summary>
    void Start(MediaPolicy media, NetworkConfig network);

    /// <summary>Nicht stören: eingehende Anrufe sofort mit "besetzt" abweisen, ohne zu klingeln.</summary>
    bool DoNotDisturb { get; set; }

    /// <summary>Ein Anruf wurde wegen <see cref="DoNotDisturb"/> abgewiesen (für die Anrufliste).</summary>
    event EventHandler<CallInfo>? IncomingRejected;

    void AddOrUpdateAccount(SipAccountConfig account);
    void RemoveAccount(Guid accountId);

    CallInfo MakeCall(Guid accountId, string destination);
    void Answer(int callId);
    void Hangup(int callId);
    void SetHold(int callId, bool hold);
    void SetMute(bool mute);
    void SendDtmf(int callId, string digits);

    /// <summary>Übergibt das Gespräch ohne Rückfrage an <paramref name="destination"/> (Blind Transfer).</summary>
    void Transfer(int callId, string destination);

    IReadOnlyList<AudioDevice> GetAudioDevices();

    /// <summary>Wählt Mikrofon, Lautsprecher und Klingelgerät per Name; null = Windows-Standardgerät.</summary>
    void SetAudioDevices(string? capture, string? playback, string? ring);
}
