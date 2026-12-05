using TelRem.Shared;

namespace TelRem.Client.Sip;

public enum RegistrationState { Unregistered, Registering, Registered, Failed }

public enum CallState { Idle, Calling, Ringing, Incoming, Connected, OnHold, Ended }

/// <param name="CalledNumber">Bei eingehenden Anrufen: die gewählte Rufnummer, falls die Anlage sie mitteilt
/// und sie mehr aussagt als der eigene Kontoname (ein Konto kann auf mehrere Nummern hören).</param>
public sealed record CallInfo(int CallId, Guid AccountId, string RemoteUri, string? RemoteName, bool Incoming, string? CalledNumber = null);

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

    /// <summary>Nicht stören gilt nur für externe Anrufer; interne (siehe <see cref="InternalMaxDigits"/>) klingeln weiter.</summary>
    bool DndExternalOnly { get; set; }

    /// <summary>Bis zu so vielen Ziffern gilt eine Anrufernummer als intern.</summary>
    int InternalMaxDigits { get; set; }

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

    /// <summary>Verbindet die Gegenstellen zweier eigener Gespräche miteinander (Übergabe nach Rückfrage).</summary>
    void TransferToCall(int callId, int targetCallId);

    /// <summary>Vor <see cref="Start"/> setzen: auch den vollständigen SIP-Verkehr protokollieren (nur zur Fehlersuche).</summary>
    bool VerboseLog { get; set; }

    IReadOnlyList<AudioDevice> GetAudioDevices();

    /// <summary>Wählt Mikrofon, Lautsprecher und Klingelgerät per Name; null = Windows-Standardgerät.</summary>
    void SetAudioDevices(string? capture, string? playback, string? ring);
}
