using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using TelRem.Shared;

namespace TelRem.Client.Services;

/// <summary>REST-Client für den TelRem-Controller (Managed-Modus).</summary>
public sealed class ControllerClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private string? _baseUrl;

    public async Task<LoginResponse> LoginAsync(string controllerUrl, string username, string password, CancellationToken ct = default) =>
        await StartSessionAsync(controllerUrl, "api/auth/login",
            new LoginRequest(username, password, Environment.MachineName), "Benutzername oder Passwort falsch.", ct);

    /// <summary>Meldet sich mit dem gespeicherten Refresh-Token an. Wirft <see cref="UnauthorizedAccessException"/>, wenn es nicht mehr gilt.</summary>
    public async Task<LoginResponse> RefreshAsync(string controllerUrl, string refreshToken, CancellationToken ct = default) =>
        await StartSessionAsync(controllerUrl, "api/auth/refresh",
            new RefreshRequest(refreshToken), "Die Anmeldung ist abgelaufen.", ct);

    public async Task<ProvisioningProfile> GetProfileAsync(CancellationToken ct = default)
    {
        using var response = await _http.GetAsync(Url("api/provisioning/me"), ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException("Die Anmeldung ist abgelaufen.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<ProvisioningProfile>(Json, ct)
               ?? throw new InvalidOperationException("Leeres Provisioning-Profil.");
    }

    public void Logout() => _http.DefaultRequestHeaders.Authorization = null;

    public void Dispose() => _http.Dispose();

    private async Task<LoginResponse> StartSessionAsync<T>(string controllerUrl, string path, T body, string unauthorizedMessage, CancellationToken ct)
    {
        _baseUrl = controllerUrl.Trim().TrimEnd('/') + "/";
        _http.DefaultRequestHeaders.Authorization = null;

        using var response = await _http.PostAsJsonAsync(Url(path), body, Json, ct);
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new UnauthorizedAccessException(unauthorizedMessage);
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new InvalidOperationException("Zu viele Versuche – bitte eine Minute warten.");
        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<LoginResponse>(Json, ct)
                    ?? throw new InvalidOperationException("Leere Antwort vom Controller.");
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return login;
    }

    private Uri Url(string path) =>
        new(new Uri(_baseUrl ?? throw new InvalidOperationException("Nicht am Controller angemeldet.")), path);
}
