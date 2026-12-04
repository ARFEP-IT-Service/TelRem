namespace TelRem.Shared;

public sealed record UserDto(Guid Id, string Username, string DisplayName, string? Email, bool IsAdmin, bool IsEnabled);

public sealed record CreateUserRequest(string Username, string DisplayName, string Password, string? Email, bool IsAdmin);

public sealed record UpdateUserRequest(string? DisplayName, string? Email, string? Password, bool? IsAdmin, bool? IsEnabled);

public sealed record SipAccountDto(
    Guid Id,
    Guid UserId,
    string Label,
    string DisplayName,
    string Username,
    string AuthUsername,
    string Domain,
    string? Proxy,
    SipTransport Transport,
    SrtpMode Srtp);

public sealed record UpsertSipAccountRequest(
    Guid UserId,
    string Label,
    string DisplayName,
    string Username,
    string? AuthUsername,
    string? Password,
    string Domain,
    string? Proxy,
    SipTransport Transport,
    SrtpMode Srtp);

public sealed record ContactDto(Guid Id, string Name, string Number);

public sealed record UpsertContactRequest(string Name, string Number);

/// <summary>Einstellungen, die der Controller an alle Clients verteilt (in der Verwaltungsoberfläche änderbar).</summary>
public sealed class ProvisioningSettings
{
    public List<string> Codecs { get; set; } = [];
    public List<IceServer> IceServers { get; set; } = [];
    public bool ForceRelay { get; set; }
    public bool AllowLocalAccounts { get; set; } = true;
    public bool AllowSettingsChange { get; set; } = true;
    public bool AllowCallRecording { get; set; }
    /// <summary>Kollegen (Benutzer mit SIP-Konto) automatisch ins Telefonbuch der Clients aufnehmen.</summary>
    public bool IncludeUsersInDirectory { get; set; } = true;
}
