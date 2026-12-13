using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace MyLang;

internal sealed record UpdateInfo(
    bool HasUpdate,
    Version CurrentVersion,
    Version? LatestVersion,
    string DownloadUrl,
    string AssetName,
    string ReleaseUrl,
    string Notes,
    string? Error = null)
{
    public string LatestVersionText => LatestVersion == null
        ? ""
        : $"v{LatestVersion.Major}.{LatestVersion.Minor}.{Math.Max(0, LatestVersion.Build)}";
}

/// <summary>GitHub Releases üzerinden yeni sürümü kontrol eder ve Setup dosyasını indirip kurar.</summary>
internal static class Updater
{
    public const string RepoOwner = "ogzhnylcn";
    public const string RepoName = "MyLang";
    public const string RepoUrl = $"https://github.com/{RepoOwner}/{RepoName}";
    private const string LatestApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private static readonly HttpClient ApiClient = new()
    {
        Timeout = TimeSpan.FromSeconds(12),
        DefaultRequestHeaders =
        {
            { "User-Agent", $"MyLang/{CurrentVersionText}" },
            { "Accept", "application/vnd.github+json" },
        },
    };

    private static readonly HttpClient DownloadClient = new()
    {
        Timeout = TimeSpan.FromMinutes(10),
        DefaultRequestHeaders =
        {
            { "User-Agent", $"MyLang/{CurrentVersionText}" },
        },
    };

    public static Version CurrentVersion
    {
        get
        {
            var v = typeof(Updater).Assembly.GetName().Version;
            return v == null ? new Version(1, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionText => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{Math.Max(0, CurrentVersion.Build)}";

    public static async Task<UpdateInfo> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await ApiClient.GetAsync(LatestApiUrl, ct);
            if (resp.StatusCode == HttpStatusCode.NotFound)
                return new UpdateInfo(false, CurrentVersion, CurrentVersion, "", "", RepoUrl + "/releases", "");

            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var root = doc.RootElement;

            string tag = root.TryGetProperty("tag_name", out var tEl) ? (tEl.GetString() ?? "") : "";
            string htmlUrl = root.TryGetProperty("html_url", out var hEl) ? (hEl.GetString() ?? RepoUrl + "/releases") : RepoUrl + "/releases";
            string notes = root.TryGetProperty("body", out var bEl) ? (bEl.GetString() ?? "") : "";

            var remote = ParseVersion(tag);
            if (remote == null)
                return new UpdateInfo(false, CurrentVersion, null, "", "", htmlUrl, notes, "Sürüm numarası okunamadı.");

            string downloadUrl = "";
            string assetName = "";
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var nEl) ? (nEl.GetString() ?? "") : "";
                    string url = a.TryGetProperty("browser_download_url", out var uEl) ? (uEl.GetString() ?? "") : "";
                    if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(url)) continue;

                    // Öncelik: Setup dosyasını seç.
                    if (string.IsNullOrEmpty(downloadUrl) || name.Contains("Setup", StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = url;
                        assetName = name;
                    }
                }
            }

            bool hasUpdate = remote > CurrentVersion;
            return new UpdateInfo(hasUpdate, CurrentVersion, remote, downloadUrl, assetName, htmlUrl, notes);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Logger.Write("Güncelleme kontrol hatası: " + ex.Message);
            return new UpdateInfo(false, CurrentVersion, null, "", "", RepoUrl + "/releases", "", "Bağlantı hatası");
        }
    }

    public static async Task<string> DownloadInstallerAsync(UpdateInfo info, IProgress<int>? progress, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(info.DownloadUrl))
            throw new InvalidOperationException("İndirme bağlantısı bulunamadı.");

        string safeName = string.IsNullOrWhiteSpace(info.AssetName)
            ? $"MyLang-Setup-{info.LatestVersionText}.exe"
            : Path.GetFileName(info.AssetName);
        string destPath = Path.Combine(Path.GetTempPath(), safeName);
        string partPath = destPath + ".part";

        using var resp = await DownloadClient.GetAsync(info.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
        resp.EnsureSuccessStatusCode();
        long? total = resp.Content.Headers.ContentLength;

        await using (var input = await resp.Content.ReadAsStreamAsync(ct))
        await using (var output = File.Create(partPath))
        {
            var buf = new byte[81920];
            long readTotal = 0;
            int lastPct = -1;
            int n;
            while ((n = await input.ReadAsync(buf, ct)) > 0)
            {
                await output.WriteAsync(buf.AsMemory(0, n), ct);
                readTotal += n;
                if (total is > 0)
                {
                    int pct = (int)Math.Clamp(readTotal * 100 / total.Value, 0, 100);
                    if (pct != lastPct) { lastPct = pct; progress?.Report(pct); }
                }
            }
        }

        if (new FileInfo(partPath).Length < 256 * 1024)
            throw new IOException("İndirilen kurulum dosyası eksik görünüyor.");

        File.Move(partPath, destPath, overwrite: true);
        progress?.Report(100);
        return destPath;
    }

    public static Version? ParseVersion(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        string s = tag.Trim().TrimStart('v', 'V');
        int dash = s.IndexOf('-');
        if (dash >= 0) s = s[..dash];
        if (!Version.TryParse(s, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
    }
}
