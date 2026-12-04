using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using TelRem.Controller.Data;
using TelRem.Controller.Services;
using TelRem.Shared;

namespace TelRem.Controller.Endpoints;

public static class ProvisioningEndpoints
{
    public static void MapProvisioningEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/provisioning/me", async (ClaimsPrincipal principal, TelRemDb db, SecretProtector secrets, SettingsService settings) =>
        {
            if (!Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var userId))
                return Results.Unauthorized();

            var user = await db.Users.Include(u => u.SipAccounts).SingleOrDefaultAsync(u => u.Id == userId);
            if (user is null || !user.IsEnabled)
                return Results.Unauthorized();

            var opt = await settings.GetProvisioningAsync();
            var accounts = user.SipAccounts
                .OrderBy(a => a.Label)
                .Select(a => new SipAccountConfig(
                    a.Id, a.Label, a.DisplayName, a.Username, a.AuthUsername,
                    secrets.Unprotect(a.ProtectedPassword), a.Domain, a.Proxy, a.Transport, a.Srtp))
                .ToList();

            var profile = new ProvisioningProfile(
                Version: 1,
                UserDisplayName: user.DisplayName,
                Accounts: accounts,
                Media: new MediaPolicy(opt.Codecs),
                Network: new NetworkConfig(opt.IceServers, opt.ForceRelay),
                Policy: new ClientPolicy(opt.AllowLocalAccounts, opt.AllowSettingsChange, opt.AllowCallRecording),
                Directory: await BuildDirectoryAsync(db, userId, opt.IncludeUsersInDirectory));

            return Results.Ok(profile);
        })
        .RequireAuthorization();
    }

    /// <summary>Gemeinsame Kontakte plus (optional) die Kollegen mit ihrer Nebenstelle, alphabetisch.</summary>
    private static async Task<List<DirectoryEntry>> BuildDirectoryAsync(TelRemDb db, Guid currentUser, bool includeUsers)
    {
        var entries = await db.Contacts.Select(c => new DirectoryEntry(c.Name, c.Number)).ToListAsync();

        if (includeUsers)
        {
            var colleagues = await db.Users
                .Where(u => u.IsEnabled && u.Id != currentUser && u.SipAccounts.Any())
                .Select(u => new { u.DisplayName, Numbers = u.SipAccounts.OrderBy(a => a.Label).Select(a => a.Username).ToList() })
                .ToListAsync();
            // Je Kollege die erste Nebenstelle – weitere Konten sind meist Zweitleitungen
            entries.AddRange(colleagues.Select(c => new DirectoryEntry(c.DisplayName, c.Numbers[0])));
        }

        return entries.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
