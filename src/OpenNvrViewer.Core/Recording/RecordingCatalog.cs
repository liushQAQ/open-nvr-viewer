using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Core.Recording;

public sealed class RecordingItem
{
    public string Path { get; init; } = "";
    public string FolderName { get; init; } = "";
    public DateTime StartTime { get; init; }
    public long SizeBytes { get; set; }
    public double DurationSeconds { get; set; }
    public bool DurationKnown { get; set; }

    public string TimeText => StartTime.ToString("yyyy-MM-dd HH:mm:ss");
}

/// <summary>Scans the recording root and provides cached durations (via ffprobe).</summary>
public sealed class RecordingCatalog
{
    private static readonly Regex NameRx = new(@"^(\d{8})_(\d{6})\.(mkv|mp4|ts)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly string[] Extensions = { ".mkv", ".mp4", ".ts" };

    private sealed class CacheEntry
    {
        public long Size { get; set; }
        public long MtimeTicks { get; set; }
        public double Duration { get; set; }
    }

    private readonly string _root;
    private readonly string _cachePath;
    private Dictionary<string, CacheEntry> _cache = new(StringComparer.OrdinalIgnoreCase);

    public RecordingCatalog(string root)
    {
        _root = root ?? "";
        _cachePath = string.IsNullOrWhiteSpace(root) ? "" : System.IO.Path.Combine(root, ".opennvr-index.json");
        LoadCache();
    }

    public static DateTime? ParseStartTime(string fileName)
    {
        var m = NameRx.Match(fileName);
        if (!m.Success) return null;
        if (DateTime.TryParseExact(m.Groups[1].Value + m.Groups[2].Value, "yyyyMMddHHmmss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            return dt;
        return null;
    }

    public List<RecordingItem> Scan()
    {
        var items = new List<RecordingItem>();
        if (string.IsNullOrWhiteSpace(_root) || !Directory.Exists(_root)) return items;

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(_root); }
        catch { return items; }

        foreach (var dir in dirs)
        {
            var folder = System.IO.Path.GetFileName(dir);
            if (folder.StartsWith('.')) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch { continue; }
            foreach (var file in files)
            {
                var ext = System.IO.Path.GetExtension(file);
                if (!Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                var start = ParseStartTime(System.IO.Path.GetFileName(file));
                if (start == null) continue;
                FileInfo fi;
                try { fi = new FileInfo(file); } catch { continue; }
                if (!fi.Exists) continue;

                var item = new RecordingItem
                {
                    Path = file,
                    FolderName = folder,
                    StartTime = start.Value,
                    SizeBytes = fi.Length
                };
                if (_cache.TryGetValue(file, out var ce) && ce.Size == fi.Length && ce.MtimeTicks == fi.LastWriteTimeUtc.Ticks)
                {
                    item.DurationSeconds = ce.Duration;
                    item.DurationKnown = ce.Duration > 0;
                }
                else
                {
                    // fall back to file mtime for unknown durations
                    item.DurationSeconds = 0;
                }
                items.Add(item);
            }
        }

        return items.OrderByDescending(i => i.StartTime).ToList();
    }

    /// <summary>Probe missing/changed durations (sequential, short timeout per file). Returns true if anything changed.</summary>
    public async Task<bool> FillDurationsAsync(IEnumerable<RecordingItem> items, string ffprobePath, CancellationToken ct = default)
    {
        bool changed = false;
        if (string.IsNullOrWhiteSpace(ffprobePath) || !File.Exists(ffprobePath)) return false;

        foreach (var it in items)
        {
            if (it.DurationKnown) continue;
            ct.ThrowIfCancellationRequested();
            try
            {
                var dur = await Ffprobe.GetDurationAsync(ffprobePath, it.Path, ct).ConfigureAwait(false);
                if (dur > 0)
                {
                    it.DurationSeconds = dur;
                    it.DurationKnown = true;
                    var fi = new FileInfo(it.Path);
                    _cache[it.Path] = new CacheEntry
                    {
                        Size = fi.Length,
                        MtimeTicks = fi.LastWriteTimeUtc.Ticks,
                        Duration = dur
                    };
                    changed = true;
                }
            }
            catch
            {
                // ignore probe errors (file might still be recording)
            }
        }
        if (changed) SaveCache();
        return changed;
    }

    private void LoadCache()
    {
        try
        {
            if (!string.IsNullOrEmpty(_cachePath) && File.Exists(_cachePath))
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, CacheEntry>>(File.ReadAllText(_cachePath));
                if (dict != null) _cache = new Dictionary<string, CacheEntry>(dict, StringComparer.OrdinalIgnoreCase);
            }
        }
        catch
        {
            _cache = new Dictionary<string, CacheEntry>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private void SaveCache()
    {
        if (string.IsNullOrEmpty(_cachePath)) return;
        try
        {
            var tmp = _cachePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_cache));
            File.Move(tmp, _cachePath, true);
        }
        catch
        {
            // cache is optional
        }
    }

    public static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "--:--";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}" : $"{ts.Minutes:00}:{ts.Seconds:00}";
    }
}
