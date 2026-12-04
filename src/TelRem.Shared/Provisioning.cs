namespace TelRem.Shared;

public enum SipTransport { Udp, Tcp, Tls, Wss }

public enum SrtpMode { Disabled, Optional, Mandatory }

/// <summary>Vollständige Konfiguration, die ein Client im Managed-Modus vom Controller erhält.</summary>
public sealed record ProvisioningProfile(
    int Version,
    string UserDisplayName,
    IReadOnlyList<SipAccountConfig> Accounts,
    MediaPolicy Media,
    NetworkConfig Network,
    ClientPolicy Policy,
    IReadOnlyList<DirectoryEntry>? Directory = null);

/// <summary>Eintrag im zentralen Telefonbuch (Kollegen und gemeinsame Kontakte).</summary>
public sealed record DirectoryEntry(string Name, string Number);

public sealed record SipAccountConfig(
    Guid Id,
    string Label,
    string DisplayName,
    string Username,
    string AuthUsername,
    string Password,
    string Domain,
    string? Proxy,
    SipTransport Transport,
    SrtpMode Srtp,
    int RegisterExpiresSeconds = 300);

public sealed record MediaPolicy(
    IReadOnlyList<string> Codecs,
    bool EchoCancellation = true,
    bool NoiseSuppression = true);

public sealed record NetworkConfig(
    IReadOnlyList<IceServer> IceServers,
    bool ForceRelay = false);

public sealed record IceServer(string Url, string? Username = null, string? Credential = null);

public sealed record ClientPolicy(
    bool AllowLocalAccounts,
    bool AllowSettingsChange,
    bool AllowCallRecording);
