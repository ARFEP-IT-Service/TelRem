using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TelRem.Controller.Data;
using TelRem.Controller.Services;
using TelRem.Shared;

namespace TelRem.Controller.Endpoints;

public static class AdminEndpoints
{
    private const int MinPasswordLength = 8;

    private static string? ValidateContact(UpsertContactRequest req) =>
        string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.Number)
            ? "Name und Nummer sind erforderlich."
            : null;

    private static bool IsIceUrl(string url) =>
        new[] { "stun:", "turn:", "turns:" }.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase) && url.Length > p.Length);

    private static bool IsSelf(ClaimsPrincipal principal, Guid userId) =>
        Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id) && id == userId;

    public static void MapAdminEndpoints(this IEndpointRouteBuilder app)
    {
        var admin = app.MapGroup("/api/admin").RequireAuthorization(p => p.RequireRole(Roles.Admin));

        // ---- Benutzer ----
        admin.MapGet("/users", async (TelRemDb db) =>
            await db.Users.OrderBy(u => u.Username).Select(u => u.ToDto()).ToListAsync());

        admin.MapGet("/users/{id:guid}", async (Guid id, TelRemDb db) =>
            await db.Users.FindAsync(id) is { } u ? Results.Ok(u.ToDto()) : Results.NotFound());

        admin.MapPost("/users", async (CreateUserRequest req, TelRemDb db, IPasswordHasher<User> hasher) =>
        {
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.DisplayName))
                return Results.BadRequest("Benutzername und Anzeigename sind erforderlich.");
            if (req.Password is not { Length: >= MinPasswordLength })
                return Results.BadRequest($"Das Passwort muss mindestens {MinPasswordLength} Zeichen lang sein.");
            if (await db.Users.AnyAsync(u => u.Username == req.Username))
                return Results.Conflict($"Benutzer '{req.Username}' existiert bereits.");

            var user = new User
            {
                Username = req.Username.Trim(),
                DisplayName = req.DisplayName.Trim(),
                Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim(),
                IsAdmin = req.IsAdmin,
            };
            user.PasswordHash = hasher.HashPassword(user, req.Password);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return Results.Created($"/api/admin/users/{user.Id}", user.ToDto());
        });

        admin.MapPut("/users/{id:guid}", async (Guid id, UpdateUserRequest req, ClaimsPrincipal principal, TelRemDb db, IPasswordHasher<User> hasher) =>
        {
            var user = await db.Users.FindAsync(id);
            if (user is null) return Results.NotFound();

            // Sich selbst aussperren verhindern – sonst gibt es womöglich keinen Administrator mehr
            if (IsSelf(principal, id) && (req.IsAdmin == false || req.IsEnabled == false))
                return Results.BadRequest("Das eigene Konto kann nicht gesperrt oder herabgestuft werden.");
            if (req.Password is { Length: > 0 and < MinPasswordLength })
                return Results.BadRequest($"Das Passwort muss mindestens {MinPasswordLength} Zeichen lang sein.");

            if (!string.IsNullOrWhiteSpace(req.DisplayName)) user.DisplayName = req.DisplayName.Trim();
            if (req.Email is not null) user.Email = string.IsNullOrWhiteSpace(req.Email) ? null : req.Email.Trim();
            if (req.IsAdmin is not null) user.IsAdmin = req.IsAdmin.Value;
            if (req.IsEnabled is not null) user.IsEnabled = req.IsEnabled.Value;
            if (!string.IsNullOrEmpty(req.Password)) user.PasswordHash = hasher.HashPassword(user, req.Password);

            await db.SaveChangesAsync();
            return Results.Ok(user.ToDto());
        });

        admin.MapDelete("/users/{id:guid}", async (Guid id, ClaimsPrincipal principal, TelRemDb db) =>
        {
            if (IsSelf(principal, id))
                return Results.BadRequest("Das eigene Konto kann nicht gelöscht werden.");
            return await db.Users.Where(u => u.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound();
        });

        // ---- SIP-Konten ----
        admin.MapGet("/accounts", async (Guid? userId, TelRemDb db) =>
            await db.SipAccounts
                .Where(a => userId == null || a.UserId == userId)
                .OrderBy(a => a.Label)
                .Select(a => a.ToDto())
                .ToListAsync());

        admin.MapPost("/accounts", async (UpsertSipAccountRequest req, TelRemDb db, SecretProtector secrets) =>
        {
            if (!await db.Users.AnyAsync(u => u.Id == req.UserId))
                return Results.BadRequest("Unbekannter Benutzer.");
            if (string.IsNullOrWhiteSpace(req.Username) || string.IsNullOrWhiteSpace(req.Domain))
                return Results.BadRequest("SIP-Benutzer und Server sind erforderlich.");

            var account = new SipAccount
            {
                UserId = req.UserId,
                Label = req.Label,
                DisplayName = req.DisplayName,
                Username = req.Username,
                AuthUsername = string.IsNullOrEmpty(req.AuthUsername) ? req.Username : req.AuthUsername,
                ProtectedPassword = secrets.Protect(req.Password ?? ""),
                Domain = req.Domain,
                Proxy = req.Proxy,
                Transport = req.Transport,
                Srtp = req.Srtp,
            };
            db.SipAccounts.Add(account);
            await db.SaveChangesAsync();
            return Results.Created($"/api/admin/accounts/{account.Id}", account.ToDto());
        });

        admin.MapPut("/accounts/{id:guid}", async (Guid id, UpsertSipAccountRequest req, TelRemDb db, SecretProtector secrets) =>
        {
            var account = await db.SipAccounts.FindAsync(id);
            if (account is null) return Results.NotFound();

            account.UserId = req.UserId;
            account.Label = req.Label;
            account.DisplayName = req.DisplayName;
            account.Username = req.Username;
            account.AuthUsername = string.IsNullOrEmpty(req.AuthUsername) ? req.Username : req.AuthUsername;
            if (req.Password is not null) account.ProtectedPassword = secrets.Protect(req.Password);
            account.Domain = req.Domain;
            account.Proxy = req.Proxy;
            account.Transport = req.Transport;
            account.Srtp = req.Srtp;

            await db.SaveChangesAsync();
            return Results.Ok(account.ToDto());
        });

        admin.MapDelete("/accounts/{id:guid}", async (Guid id, TelRemDb db) =>
            await db.SipAccounts.Where(a => a.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());

        // ---- Zentrales Telefonbuch ----
        admin.MapGet("/contacts", async (TelRemDb db) =>
            await db.Contacts.OrderBy(c => c.Name).Select(c => c.ToDto()).ToListAsync());

        admin.MapPost("/contacts", async (UpsertContactRequest req, TelRemDb db) =>
        {
            if (ValidateContact(req) is { } error) return Results.BadRequest(error);
            var contact = new Contact { Name = req.Name.Trim(), Number = req.Number.Trim() };
            db.Contacts.Add(contact);
            await db.SaveChangesAsync();
            return Results.Created($"/api/admin/contacts/{contact.Id}", contact.ToDto());
        });

        admin.MapPut("/contacts/{id:guid}", async (Guid id, UpsertContactRequest req, TelRemDb db) =>
        {
            if (ValidateContact(req) is { } error) return Results.BadRequest(error);
            var contact = await db.Contacts.FindAsync(id);
            if (contact is null) return Results.NotFound();
            contact.Name = req.Name.Trim();
            contact.Number = req.Number.Trim();
            await db.SaveChangesAsync();
            return Results.Ok(contact.ToDto());
        });

        admin.MapDelete("/contacts/{id:guid}", async (Guid id, TelRemDb db) =>
            await db.Contacts.Where(c => c.Id == id).ExecuteDeleteAsync() > 0 ? Results.NoContent() : Results.NotFound());

        // ---- Einstellungen, die an alle Clients verteilt werden ----
        admin.MapGet("/settings", async (SettingsService settings) => await settings.GetProvisioningAsync());

        admin.MapPut("/settings", async (ProvisioningSettings req, SettingsService settings) =>
        {
            req.Codecs = req.Codecs.Select(c => c.Trim()).Where(c => c.Length > 0).Distinct().ToList();
            req.IceServers = req.IceServers.Where(s => !string.IsNullOrWhiteSpace(s.Url)).Select(s => s with { Url = s.Url.Trim() }).ToList();
            if (req.Codecs.Count == 0)
                return Results.BadRequest("Mindestens ein Codec ist erforderlich.");
            if (req.IceServers.FirstOrDefault(s => !IsIceUrl(s.Url)) is { } bad)
                return Results.BadRequest($"'{bad.Url}' ist keine gültige Adresse. Erwartet wird stun:, turn: oder turns: gefolgt vom Server.");

            await settings.SaveProvisioningAsync(req);
            return Results.Ok(req);
        });
    }
}
