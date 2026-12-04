namespace TelRem.Shared;

public sealed record LoginRequest(string Username, string Password, string? DeviceName = null);

public sealed record LoginResponse(string AccessToken, DateTimeOffset ExpiresAt, string DisplayName, bool IsAdmin, string? RefreshToken = null);

public sealed record RefreshRequest(string RefreshToken);
