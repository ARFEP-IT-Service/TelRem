using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using TelRem.Controller.Data;
using TelRem.Controller.Endpoints;
using TelRem.Controller.Services;
using TelRem.Shared;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---- Konfiguration ----
var jwt = config.GetSection("Jwt").Get<JwtOptions>() ?? new JwtOptions();
if (Encoding.UTF8.GetByteCount(jwt.SigningKey) < 32)
    throw new InvalidOperationException("Jwt:SigningKey muss mindestens 32 Bytes lang sein.");

builder.Services.AddSingleton(jwt);
builder.Services.AddSingleton(new ProvisioningDefaults(config.GetSection("Provisioning").Get<ProvisioningSettings>() ?? new ProvisioningSettings()));
builder.Services.AddScoped<SettingsService>();

// ---- Relay: Erreichbarkeit ohne Portfreigabe (optional) ----
builder.Services.AddSingleton(config.GetSection("Relay").Get<RelayOptions>() ?? new RelayOptions());
builder.Services.AddHostedService<RelayAgent>();
// Hinter Relay/Reverse-Proxy die echte Client-Adresse verwenden (Standard: nur von localhost akzeptiert)
builder.Services.Configure<ForwardedHeadersOptions>(o => o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto);

builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

// ---- Datenbank ----
// "Postgres" (Standard, Produktion) oder "Sqlite" (Entwicklung / kleine Installationen ohne DB-Server)
var dbProvider = config["Database:Provider"] ?? "Postgres";
builder.Services.AddDbContext<TelRemDb>(o =>
{
    if (dbProvider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
        o.UseSqlite(config.GetConnectionString("TelRemSqlite") ?? "Data Source=telrem.db");
    else
        o.UseNpgsql(config.GetConnectionString("TelRem"));
});

// ---- Sicherheit ----
builder.Services.AddDataProtection()
    .SetApplicationName("TelRem")
    .PersistKeysToFileSystem(new DirectoryInfo(config["DataProtection:KeysPath"] ?? "./keys"));

builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<TokenService>();
builder.Services.AddSingleton<SecretProtector>();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.MapInboundClaims = true;
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = jwt.GetKey(),
            ValidateIssuerSigningKey = true,
        };
    });
builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

// ---- Datenbank initialisieren + Admin anlegen ----
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TelRemDb>();
    await SchemaUpgrade.EnsureAsync(db, app.Logger);

    if (!await db.Users.AnyAsync())
    {
        var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var admin = new User
        {
            Username = config["Bootstrap:AdminUser"] ?? "admin",
            DisplayName = "Administrator",
            IsAdmin = true,
        };
        admin.PasswordHash = hasher.HashPassword(admin, config["Bootstrap:AdminPassword"] ?? "admin");
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        app.Logger.LogWarning("Admin-Benutzer '{User}' angelegt – Passwort bitte sofort ändern!", admin.Username);
    }
}

app.UseForwardedHeaders();

// Verwaltungsoberfläche (wwwroot/admin)
app.UseDefaultFiles();
app.UseStaticFiles();
app.MapGet("/", () => Results.Redirect("/admin/")).AllowAnonymous();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapAuthEndpoints();
app.MapProvisioningEndpoints();
app.MapAdminEndpoints();

app.Run();
