using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TelRem.Controller.Data;
using TelRem.Controller.Services;
using TelRem.Shared;

namespace TelRem.Controller.Endpoints;

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/auth/login", async (LoginRequest req, TelRemDb db, IPasswordHasher<User> hasher, TokenService tokens) =>
        {
            var user = await db.Users.SingleOrDefaultAsync(u => u.Username == req.Username);
            if (user is null || !user.IsEnabled)
                return Results.Unauthorized();

            var result = hasher.VerifyHashedPassword(user, user.PasswordHash, req.Password);
            if (result == PasswordVerificationResult.Failed)
                return Results.Unauthorized();

            if (result == PasswordVerificationResult.SuccessRehashNeeded)
            {
                user.PasswordHash = hasher.HashPassword(user, req.Password);
                await db.SaveChangesAsync();
            }

            return Results.Ok(CreateSession(user, tokens));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login");

        // Wiederanmeldung ohne Passwort (z. B. nach Neustart des Clients)
        app.MapPost("/api/auth/refresh", async (RefreshRequest req, TelRemDb db, TokenService tokens) =>
        {
            if (await tokens.ValidateRefreshAsync(req.RefreshToken) is not { } refresh)
                return Results.Unauthorized();

            var user = await db.Users.FindAsync(refresh.UserId);
            if (user is null || !user.IsEnabled || TokenService.Stamp(user) != refresh.Stamp)
                return Results.Unauthorized();

            return Results.Ok(CreateSession(user, tokens));
        })
        .AllowAnonymous()
        .RequireRateLimiting("login");
    }

    private static LoginResponse CreateSession(User user, TokenService tokens)
    {
        var (token, expires) = tokens.Issue(user);
        return new LoginResponse(token, expires, user.DisplayName, user.IsAdmin, tokens.IssueRefresh(user));
    }
}
