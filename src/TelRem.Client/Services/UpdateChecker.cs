using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelRem.Client.Services;

/// <param name="ReleaseUrl">Seite der Veröffentlichung ("Was ist neu").</param>
/// <param name="SetupUrl">Direkter Link zur Setup-Datei, falls die Veröffentlichung eine enthält.</param>
public sealed record UpdateInfo(Version Version, string ReleaseUrl, string? SetupUrl);

public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Fragt bei GitHub nach der neuesten Veröffentlichung. Mehr nicht: Die App lädt nichts herunter und startet
/// kein Setup – sie zeigt nur einen Hinweis und öffnet auf Wunsch den Download im Browser.
/// </summary>
public sealed partial class UpdateChecker
{
    public const string Repository = "ARFEP-IT-Service/TelRem";
    private const string ReleasesPrefix = $"https://github.com/{Repository}/releases/";

    /// <summary>
    /// Einzige Gegenstelle ist api.github.com. Nur im stillen Testmodus lässt sich die Adresse umbiegen
    /// (lokaler Testserver) – in einer normalen Installation hat die Variable keine Wirkung.
    /// </summary>
    private static string ApiBase =>
        AppPaths.Quiet && Environment.GetEnvironmentVariable("TELREM_UPDATE_API") is { Length: > 0 } test
            ? test.TrimEnd('/')
            : "https://api.github.com";

    public static Version CurrentVersion { get; } = Normalize(typeof(UpdateChecker).Assembly.GetName().Version ?? new Version(0, 0, 0));

    /// <summary>Mit dem Setup installiert (dann gibt es den Deinstaller neben der Programmdatei) oder nur entpackt?</summary>
    public static bool IsInstalled => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));

    /// <summary>Neueste Veröffentlichung; null, wenn es (noch) keine gibt.</summary>
    public async Task<UpdateInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TelRem", CurrentVersion.ToString()));
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        try
        {
            using var response = await http.GetAsync($"{ApiBase}/repos/{Repository}/releases/latest", ct);
            if (response.StatusCode == HttpStatusCode.NotFound) return null;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateException("GitHub nimmt gerade keine Anfragen an – bitte später erneut versuchen.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateException($"GitHub antwortet mit {(int)response.StatusCode}.");
            return Parse(await response.Content.ReadAsStringAsync(ct));
        }
        catch (HttpRequestException) { throw new UpdateException("Keine Verbindung zu GitHub."); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new UpdateException("GitHub antwortet nicht."); }
    }

    /// <summary>
    /// Liest die Antwort von GitHub. Links werden nur übernommen, wenn sie wirklich in die Veröffentlichungen
    /// dieses Projekts zeigen – die App öffnet später nichts anderes im Browser.
    /// </summary>
    public static UpdateInfo Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var tag = root.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version))
                throw new UpdateException($"Unerwartete Versionsangabe „{tag}“.");

            var releaseUrl = root.GetProperty("html_url").GetString() ?? "";
            if (!releaseUrl.StartsWith(ReleasesPrefix, StringComparison.Ordinal))
                throw new UpdateException("Die Antwort verweist nicht auf die Veröffentlichungen von TelRem.");

            string? setup = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (SetupName().IsMatch(name) && url.StartsWith(ReleasesPrefix + "download/", StringComparison.Ordinal))
                    {
                        setup = url;
                        break;
                    }
                }
            }
            return new UpdateInfo(Normalize(version), releaseUrl, setup);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new UpdateException("Unerwartete Antwort von GitHub.");
        }
    }

    public static bool IsNewer(Version latest, Version current) => Normalize(latest) > Normalize(current);

    /// <summary>Öffnet eine Seite im Standardbrowser. Im stillen Testmodus wird sie nur notiert.</summary>
    public static void OpenInBrowser(string url)
    {
        if (!url.StartsWith(ReleasesPrefix, StringComparison.Ordinal)) return;
        if (AppPaths.Quiet)
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.AppendAllLines(Path.Combine(AppPaths.DataDir, "opened-urls.txt"), [url]);
            return;
        }
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>"1.2" und "1.2.0.0" sollen gleich sein.</summary>
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    [GeneratedRegex(@"^TelRem-Setup-\d+(\.\d+){1,3}\.exe$")]
    private static partial Regex SetupName();
}
