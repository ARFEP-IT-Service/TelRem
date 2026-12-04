using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using TelRem.Controller.Data;

namespace TelRem.Controller.Services;

public sealed class JwtOptions
{
    public string Issuer { get; set; } = "telrem-controller";
    public string Audience { get; set; } = "telrem";
    public string SigningKey { get; set; } = "";
    public int LifetimeHours { get; set; } = 12;
    /// <summary>Wie lange ein Client angemeldet bleibt, ohne das Passwort erneut einzugeben.</summary>
    public int RefreshLifetimeDays { get; set; } = 30;

    public SymmetricSecurityKey GetKey() => new(Encoding.UTF8.GetBytes(SigningKey));

    /// <summary>Eigene Audience, damit ein Refresh-Token nie als Zugriffstoken akzeptiert wird.</summary>
    public string RefreshAudience => Audience + "-refresh";
}

public sealed class TokenService(JwtOptions options)
{
    private const string StampClaim = "stamp";
    private readonly JsonWebTokenHandler _handler = new();

    public (string Token, DateTimeOffset ExpiresAt) Issue(User user)
    {
        var expires = DateTimeOffset.UtcNow.AddHours(options.LifetimeHours);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.UniqueName, user.Username),
            new("role", user.IsAdmin ? Roles.Admin : Roles.User),
        };

        return (Create(claims, options.Audience, expires), expires);
    }

    /// <summary>
    /// Langlebiges Token für die automatische Wiederanmeldung. Es ist an das aktuelle Passwort gebunden:
    /// nach einer Passwortänderung (oder Sperrung des Benutzers) wird es abgelehnt.
    /// </summary>
    public string IssueRefresh(User user)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(StampClaim, Stamp(user)),
        };
        return Create(claims, options.RefreshAudience, DateTimeOffset.UtcNow.AddDays(options.RefreshLifetimeDays));
    }

    /// <summary>Liefert die Benutzer-ID, wenn das Refresh-Token gültig signiert und nicht abgelaufen ist.</summary>
    public async Task<(Guid UserId, string Stamp)?> ValidateRefreshAsync(string token)
    {
        var result = await _handler.ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = options.Issuer,
            ValidAudience = options.RefreshAudience,
            IssuerSigningKey = options.GetKey(),
            ValidateIssuerSigningKey = true,
        });
        if (!result.IsValid) return null;

        return result.Claims.TryGetValue(JwtRegisteredClaimNames.Sub, out var sub) && Guid.TryParse(sub?.ToString(), out var id)
               && result.Claims.TryGetValue(StampClaim, out var stamp) && stamp is string s
            ? (id, s)
            : null;
    }

    public static string Stamp(User user) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(user.PasswordHash)), 0, 12);

    private string Create(IEnumerable<Claim> claims, string audience, DateTimeOffset expires) =>
        _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = options.Issuer,
            Audience = audience,
            Subject = new ClaimsIdentity(claims),
            Expires = expires.UtcDateTime,
            SigningCredentials = new SigningCredentials(options.GetKey(), SecurityAlgorithms.HmacSha256),
        });
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}
