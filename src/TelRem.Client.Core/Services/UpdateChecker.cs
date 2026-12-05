using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TelRem.Client.Services;

/// <param name="ReleaseUrl">Seite der Veröffentlichung ("Was ist neu").</param>
/// <param name="SetupUrl">Direkter Link zur Setup-Datei, falls die Veröffentlichung eine enthält.</param>
/// <param name="SetupSha256">Prüfsumme der Setup-Datei, wie GitHub sie für die Veröffentlichung angibt (hexadezimal).</param>
public sealed record UpdateInfo(Version Version, string ReleaseUrl, string? SetupUrl, string? SetupSha256 = null)
{
    /// <summary>Nur mit Prüfsumme lädt und startet die App das Setup selbst.</summary>
    public bool CanInstall => SetupUrl is not null && SetupSha256 is not null;
}

public sealed class UpdateException(string message) : Exception(message);

/// <summary>
/// Fragt bei GitHub nach der neuesten Veröffentlichung und kann deren Setup laden und starten. Geladen wird nur
/// aus den Veröffentlichungen dieses Projekts, gestartet nur nach bestandener Prüfsumme.
/// </summary>
public sealed partial class UpdateChecker
{
    public const string Repository = "ARFEP-IT-Service/TelRem";
    private const string ReleasesPrefix = $"https://github.com/{Repository}/releases/";
    private const long MaxSetupBytes = 300L * 1024 * 1024;

    /// <summary>
    /// Einzige Gegenstelle ist api.github.com. Nur im stillen Testmodus lässt sich die Adresse umbiegen
    /// (lokaler Testserver) – in einer normalen Installation hat die Variable keine Wirkung.
    /// </summary>
    private static string ApiBase => TestServer ?? "https://api.github.com";

    private static string? TestServer =>
        AppPaths.Quiet && Environment.GetEnvironmentVariable("TELREM_UPDATE_API") is { Length: > 0 } test ? test.TrimEnd('/') : null;

    /// <summary>Hier liegt ein geladenes Setup, bis es gestartet wurde.</summary>
    private static string DownloadDir =>
        Environment.GetEnvironmentVariable("TELREM_DATA_DIR") is { Length: > 0 }
            ? Path.Combine(AppPaths.DataDir, "updates")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TelRem", "updates");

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

            string? setup = null, sha256 = null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() ?? "" : "";
                    if (SetupName().IsMatch(name) && url.StartsWith(ReleasesPrefix + "download/", StringComparison.Ordinal))
                    {
                        setup = url;
                        var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() ?? "" : "";
                        if (Sha256Digest().Match(digest) is { Success: true } m) sha256 = m.Groups[1].Value.ToLowerInvariant();
                        break;
                    }
                }
            }
            return new UpdateInfo(Normalize(version), releaseUrl, setup, sha256);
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
        if (PlatformHooks.OpenUrl is { } open) open(url);
        else Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    /// <summary>
    /// Lädt das Setup der Veröffentlichung und vergleicht es mit der Prüfsumme von GitHub. Stimmt sie nicht,
    /// wird die Datei gelöscht und nichts gestartet.
    /// </summary>
    /// <returns>Pfad der geprüften Setup-Datei.</returns>
    public async Task<string> DownloadSetupAsync(UpdateInfo update, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (update.SetupUrl is not { } url || update.SetupSha256 is not { } expected || !url.StartsWith(ReleasesPrefix + "download/", StringComparison.Ordinal))
            throw new UpdateException("Für diese Version gibt es kein prüfbares Setup.");
        // Im stillen Testmodus kommt auch die Datei vom lokalen Testserver
        if (TestServer is { } test) url = test + url["https://github.com".Length..];

        CleanDownloads();
        Directory.CreateDirectory(DownloadDir);
        var path = Path.Combine(DownloadDir, $"TelRem-Setup-{update.Version.ToString(3)}.exe");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("TelRem", CurrentVersion.ToString()));
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) throw new UpdateException($"Download nicht möglich (GitHub antwortet mit {(int)response.StatusCode}).");
            var total = response.Content.Headers.ContentLength;
            if (total > MaxSetupBytes) throw new UpdateException("Die Setup-Datei ist unerwartet groß.");

            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await response.Content.ReadAsStreamAsync(ct))
            await using (var target = File.Create(path))
            {
                var buffer = new byte[81920];
                long done = 0;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    if ((done += n) > MaxSetupBytes) throw new UpdateException("Die Setup-Datei ist unerwartet groß.");
                    sha.AppendData(buffer, 0, n);
                    await target.WriteAsync(buffer.AsMemory(0, n), ct);
                    if (total > 0) progress?.Report((double)done / total.Value);
                }
            }
            if (!Convert.ToHexString(sha.GetHashAndReset()).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("Die Prüfsumme der geladenen Datei stimmt nicht – es wurde nichts installiert.");
            return path;
        }
        catch (Exception ex)
        {
            try { File.Delete(path); } catch (IOException) { }
            if (ex is HttpRequestException or IOException) throw new UpdateException("Der Download ist fehlgeschlagen.");
            if (ex is TaskCanceledException && !ct.IsCancellationRequested) throw new UpdateException("Der Download hat zu lange gedauert.");
            throw;
        }
    }

    /// <summary>
    /// Startet das geprüfte Setup ohne Fenster. Es ersetzt die Programmdateien und startet TelRem danach wieder –
    /// der Aufrufer muss die App direkt im Anschluss beenden.
    /// </summary>
    /// <param name="background">TelRem danach nur im Infobereich starten (so, wie es vorher lief).</param>
    public static void StartSetup(string path, bool background)
    {
        var arguments = $"/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /UPDATE={(background ? "background" : "show")}";
        if (AppPaths.Quiet)
        {
            // Tests starten nie ein Setup – sie notieren nur, was gestartet worden wäre
            File.AppendAllLines(Path.Combine(AppPaths.DataDir, "started-setups.txt"), [$"{Path.GetFileName(path)} {arguments}"]);
            return;
        }
        Process.Start(new ProcessStartInfo(path, arguments) { UseShellExecute = false });
    }

    /// <summary>Entfernt Setup-Dateien früherer Updates.</summary>
    public static void CleanDownloads()
    {
        try
        {
            if (!Directory.Exists(DownloadDir)) return;
            foreach (var file in Directory.EnumerateFiles(DownloadDir, "TelRem-Setup-*.exe")) File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>"1.2" und "1.2.0.0" sollen gleich sein.</summary>
    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    [GeneratedRegex(@"^TelRem-Setup-\d+(\.\d+){1,3}\.exe$")]
    private static partial Regex SetupName();

    [GeneratedRegex(@"^sha256:([0-9a-fA-F]{64})$")]
    private static partial Regex Sha256Digest();
}
