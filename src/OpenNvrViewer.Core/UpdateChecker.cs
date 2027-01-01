using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace OpenNvrViewer.Core;

/// <summary>One entry from the public version.json update manifest.</summary>
public sealed class UpdateInfo
{
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string Url { get; init; } = "";
    public IReadOnlyList<string> Mirrors { get; init; } = Array.Empty<string>();
    public string Sha256 { get; init; } = "";
    public string Page { get; init; } = "";

    /// <summary>Primary package URL followed by optional mirrors (all served the same SHA-256-verified zip).</summary>
    public IReadOnlyList<string> CandidateUrls
    {
        get
        {
            var list = new List<string> { Url };
            foreach (var m in Mirrors)
                if (!list.Contains(m, StringComparer.OrdinalIgnoreCase)) list.Add(m);
            return list;
        }
    }

    public string ReleasePage => string.IsNullOrWhiteSpace(Page)
        ? "https://github.com/liushQAQ/open-nvr-viewer/releases/latest"
        : Page;
}

public sealed class UpdateCheckException : Exception
{
    public UpdateCheckException(string message) : base(message) { }
}

/// <summary>
/// Public update manifest / package handling. Only fetches the public version.json and the
/// release zip referenced by it; never sends device, account or usage data.
/// </summary>
public static class UpdateChecker
{
    public const string DefaultReleasePage = "https://github.com/liushQAQ/open-nvr-viewer/releases/latest";
    private const int MaxManifestBytes = 512 * 1024;

    /// <summary>Default public manifests (jsDelivr first, raw GitHub as fallback).</summary>
    public static readonly string[] DefaultManifestUrls =
    {
        "https://cdn.jsdelivr.net/gh/liushQAQ/open-nvr-viewer@main/version.json",
        "https://raw.githubusercontent.com/liushQAQ/open-nvr-viewer/main/version.json"
    };

    public static string NormalizeVersion(string? version)
    {
        var v = (version ?? "").Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase)) v = v[1..];
        return v.Trim();
    }

    /// <summary>Parse version.json. Returns null when required fields are missing.</summary>
    public static UpdateInfo? ParseManifest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            var version = NormalizeVersion(GetString(root, "version"));
            var url = GetString(root, "url");
            if (url.Length == 0) url = GetString(root, "zip");
            if (url.Length == 0) url = GetString(root, "download");
            var sha = GetString(root, "sha256");
            if (sha.Length == 0) sha = GetString(root, "sha256sum");
            var notes = GetString(root, "notes");
            if (notes.Length == 0) notes = GetString(root, "changelog");
            var page = GetString(root, "page");
            var mirrors = new List<string>();
            foreach (var key in new[] { "mirrors", "urls", "fallback" })
            {
                foreach (var raw in GetStringArray(root, key))
                {
                    if (!IsAllowedUrl(raw)) continue;
                    var trimmed = raw.Trim();
                    if (string.Equals(trimmed, url, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!mirrors.Contains(trimmed, StringComparer.OrdinalIgnoreCase)) mirrors.Add(trimmed);
                }
            }

            if (version.Length == 0 || url.Length == 0) return null;
            sha = sha.Trim().ToLowerInvariant();
            if (sha.Length != 64 || !sha.All(Uri.IsHexDigit)) return null;
            if (!IsAllowedUrl(url)) return null;

            return new UpdateInfo
            {
                Version = version,
                Notes = notes,
                Url = url,
                Mirrors = mirrors,
                Sha256 = sha,
                Page = IsAllowedUrl(page) ? page : ""
            };
        }
        catch
        {
            return null;
        }
    }

    private static string GetString(JsonElement obj, string name)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) &&
                p.Value.ValueKind == JsonValueKind.String)
                return (p.Value.GetString() ?? "").Trim();
        }
        return "";
    }

    private static IEnumerable<string> GetStringArray(JsonElement obj, string name)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
            if (p.Value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in p.Value.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String)
                        yield return (item.GetString() ?? "").Trim();
            }
            else if (p.Value.ValueKind == JsonValueKind.String)
            {
                yield return (p.Value.GetString() ?? "").Trim();
            }
        }
    }

    /// <summary>Public HTTPS URL; plain HTTP is only accepted for local loopback testing manifests.</summary>
    public static bool IsAllowedUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        if (!Uri.TryCreate(raw.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme == Uri.UriSchemeHttps) return true;
        if (u.Scheme == Uri.UriSchemeHttp && (u.IsLoopback || string.Equals(u.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    /// <summary>1 = a is newer, 0 = same, -1 = a is older.</summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = NumericParts(a);
        var pb = NumericParts(b);
        var n = Math.Max(pa.Count, pb.Count);
        for (int i = 0; i < n; i++)
        {
            var x = i < pa.Count ? pa[i] : 0;
            var y = i < pb.Count ? pb[i] : 0;
            if (x != y) return x > y ? 1 : -1;
        }
        return 0;
    }

    public static bool IsNewer(string? remote, string? current) => CompareVersions(remote, current) > 0;

    private static List<int> NumericParts(string? version)
    {
        var result = new List<int>();
        var cleaned = NormalizeVersion(version).ToLowerInvariant();
        foreach (var seg in cleaned.Split('.', '-', '_', '+', ' '))
        {
            int i = 0;
            while (i < seg.Length && char.IsDigit(seg[i])) i++;
            if (i > 0 && int.TryParse(seg.AsSpan(0, i), out var n)) result.Add(n);
        }
        return result;
    }

    /// <summary>
    /// Fetch all manifest URLs in parallel and keep the highest valid version (so a stale CDN
    /// copy never hides a newer raw-GitHub copy). As soon as one succeeds, remaining URLs get a
    /// short grace window, then are cancelled — so one blocked CDN never delays the check by 8s.
    /// </summary>
    public static async Task<UpdateInfo> FetchLatestAsync(HttpClient http, IEnumerable<string> manifestUrls, CancellationToken ct = default)
    {
        var urls = manifestUrls
            .Where(IsAllowedUrl)
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (urls.Count == 0) throw new UpdateCheckException("没有可用的更新地址");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = urls.Select(u => FetchOneAsync(http, u, linked.Token)).ToList();
        UpdateInfo? best = null;
        var errors = new List<string>();

        while (pending.Count > 0)
        {
            var done = await Task.WhenAny(pending);
            pending.Remove(done);
            var (info, error) = await done;
            if (info != null && (best == null || CompareVersions(info.Version, best.Version) > 0)) best = info;
            else if (error != null) errors.Add(error);

            if (best == null) continue;

            if (pending.Count > 0)
            {
                // Give slower sources a brief chance to report a higher version, but never block long.
                await Task.WhenAny(Task.WhenAll(pending), Task.Delay(1200));
                foreach (var t in pending)
                {
                    if (!t.IsCompletedSuccessfully) continue;
                    var (other, _) = t.Result;
                    if (other != null && CompareVersions(other.Version, best.Version) > 0) best = other;
                }
            }
            linked.Cancel();
            break;
        }

        if (best != null) return best;
        var detail = errors.Count > 0 ? errors[0] : "网络不可用";
        throw new UpdateCheckException(detail);
    }

    private static async Task<(UpdateInfo? Info, string? Error)> FetchOneAsync(HttpClient http, string url, CancellationToken outer)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(outer);
            cts.CancelAfter(TimeSpan.FromSeconds(8));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
            req.Headers.Pragma.ParseAdd("no-cache");
            req.Headers.UserAgent.ParseAdd("OpenNvrViewer-Updater/1.0");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode) return (null, $"HTTP {(int)resp.StatusCode}");
            var text = await ReadLimitedStringAsync(resp.Content, MaxManifestBytes, cts.Token);
            var info = ParseManifest(text);
            return info == null ? (null, "清单格式错误") : (info, null);
        }
        catch (OperationCanceledException) when (!outer.IsCancellationRequested)
        {
            return (null, "请求超时");
        }
        catch (Exception ex)
        {
            return outer.IsCancellationRequested ? (null, null) : (null, ex.Message);
        }
    }

    private static async Task<string> ReadLimitedStringAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        if (content.Headers.ContentLength is long len && len > maxBytes)
            throw new InvalidDataException("清单文件过大");
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + n > maxBytes) throw new InvalidDataException("清单文件过大");
            ms.Write(buf, 0, n);
        }
        await ms.FlushAsync(ct);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    public static string Sha256File(string path)
    {
        using var sha = SHA256.Create();
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = sha.ComputeHash(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>
    /// Download a package to <paramref name="destPath"/> while hashing it, reject on SHA-256
    /// mismatch, and only then move it into place. Reuses an existing valid file.
    /// </summary>
    public static Task DownloadVerifiedAsync(
        HttpClient http, string url, string destPath, string expectedSha256,
        IProgress<double>? progress = null, CancellationToken ct = default)
        => DownloadVerifiedAsync(http, new[] { url }, destPath, expectedSha256, progress, ct);

    /// <summary>
    /// Download from the first URL that works, falling through to mirrors in order. Every
    /// candidate must match the same SHA-256, so mirrors/proxies cannot tamper with the package.
    /// </summary>
    public static async Task DownloadVerifiedAsync(
        HttpClient http, IReadOnlyList<string> urls, string destPath, string expectedSha256,
        IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var candidates = (urls ?? Array.Empty<string>())
            .Where(IsAllowedUrl)
            .Select(u => u.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (candidates.Count == 0) throw new UpdateCheckException("更新包地址无效");
        var expected = (expectedSha256 ?? "").Trim().ToLowerInvariant();
        if (expected.Length != 64) throw new UpdateCheckException("更新清单缺少 SHA-256 校验值");

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        if (File.Exists(destPath) && string.Equals(Sha256File(destPath), expected, StringComparison.OrdinalIgnoreCase))
        {
            progress?.Report(1.0);
            return;
        }

        var errors = new List<string>();
        foreach (var url in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadOneAsync(http, url, destPath, expected, progress, ct);
                return;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
            }
        }
        throw new UpdateCheckException(errors.Count > 0 ? errors[0] : "下载失败");
    }

    private static async Task DownloadOneAsync(
        HttpClient http, string url, string destPath, string expected,
        IProgress<double>? progress, CancellationToken ct)
    {
        var part = destPath + ".part";
        try { if (File.Exists(part)) File.Delete(part); } catch { }

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromMinutes(15));
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.UserAgent.ParseAdd("OpenNvrViewer-Updater/1.0");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!resp.IsSuccessStatusCode)
                throw new UpdateCheckException($"下载失败：HTTP {(int)resp.StatusCode}");

            var total = resp.Content.Headers.ContentLength ?? -1;
            var buffer = new byte[128 * 1024];
            long received = 0;
            int lastPct = -1;
            string actual;
            using (var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using (var input = await resp.Content.ReadAsStreamAsync(cts.Token))
                await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 128 * 1024, true))
                {
                    int n;
                    while ((n = await input.ReadAsync(buffer, cts.Token)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, n), cts.Token);
                        sha.AppendData(buffer, 0, n);
                        received += n;
                        if (total > 0)
                        {
                            var pct = (int)Math.Clamp(received * 100.0 / total, 0, 100);
                            if (pct != lastPct)
                            {
                                lastPct = pct;
                                progress?.Report(pct / 100.0);
                            }
                        }
                    }
                    await output.FlushAsync(cts.Token);
                }
                actual = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
            }

            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new UpdateCheckException("更新包 SHA-256 校验失败");
            File.Move(part, destPath, true);
            progress?.Report(1.0);
        }
        catch
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            throw;
        }
    }

    /// <summary>Verify zip hash, extract into a clean staging folder and check it contains the app exe.</summary>
    public static string ExtractPackage(string zipPath, string expectedSha256, string stageDir)
    {
        if (!File.Exists(zipPath)) throw new UpdateCheckException("更新包不存在");
        var actual = Sha256File(zipPath);
        if (!string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateCheckException("更新包 SHA-256 校验失败");

        if (Directory.Exists(stageDir))
        {
            // Guard: never recursively delete anything that is not our own staging folder.
            var full = Path.GetFullPath(stageDir);
            var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "OpenNvrViewer")).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !full.Contains($"{Path.DirectorySeparatorChar}updates{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                throw new UpdateCheckException("更新暂存目录无效");
            Directory.Delete(stageDir, true);
        }
        Directory.CreateDirectory(stageDir);

        var stageFull = Path.GetFullPath(stageDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                var dest = Path.GetFullPath(Path.Combine(stageDir, entry.FullName));
                if (!dest.StartsWith(stageFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    throw new UpdateCheckException("更新包包含无效路径");
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }

        if (!File.Exists(Path.Combine(stageDir, "OpenNvrViewer.exe")))
            throw new UpdateCheckException("更新包缺少 OpenNvrViewer.exe");
        return stageDir;
    }
}
