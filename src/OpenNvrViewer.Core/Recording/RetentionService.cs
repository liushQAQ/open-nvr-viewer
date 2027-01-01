namespace OpenNvrViewer.Core.Recording;

/// <summary>Storage retention: delete recordings older than N days and/or above a size quota.</summary>
public static class RetentionService
{
    private static readonly string[] Extensions = { ".mkv", ".mp4", ".ts" };

    /// <summary>Total size of all recording files under root, in bytes.</summary>
    public static long GetTotalSize(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return 0;
        long total = 0;
        foreach (var f in EnumerateRecordings(root))
        {
            try { total += new FileInfo(f).Length; } catch { }
        }
        return total;
    }

    public static int CountFiles(string root)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return 0;
        return EnumerateRecordings(root).Count();
    }

    /// <summary>
    /// Purge old / excess recordings. Files modified within the last 90 seconds are treated as active and skipped.
    /// Returns the number of deleted files.
    /// </summary>
    public static int Purge(string root, int retentionDays, double maxStorageGb, IEnumerable<string>? activeFiles = null)
    {
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)) return 0;

        var active = new HashSet<string>(activeFiles ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var now = DateTime.UtcNow;
        var files = new List<(string Path, long Size, DateTime WriteUtc)>();

        foreach (var f in EnumerateRecordings(root))
        {
            if (active.Contains(f)) continue;
            try
            {
                var fi = new FileInfo(f);
                if (!fi.Exists) continue;
                if ((now - fi.LastWriteTimeUtc).TotalSeconds < 90) continue; // probably still being written
                files.Add((f, fi.Length, fi.LastWriteTimeUtc));
            }
            catch { }
        }

        int deleted = 0;
        var remaining = new List<(string Path, long Size, DateTime WriteUtc)>();

        // 1) age-based retention
        if (retentionDays > 0)
        {
            var cutoff = now.AddDays(-retentionDays);
            foreach (var f in files)
            {
                if (f.WriteUtc < cutoff)
                {
                    if (TryDelete(f.Path)) deleted++;
                }
                else remaining.Add(f);
            }
        }
        else
        {
            remaining = files;
        }

        // 2) size quota (delete oldest first)
        if (maxStorageGb > 0)
        {
            long maxBytes = (long)(maxStorageGb * 1024d * 1024d * 1024d);
            long total = remaining.Sum(f => f.Size);
            foreach (var f in remaining.OrderBy(f => f.WriteUtc))
            {
                if (total <= maxBytes) break;
                if (TryDelete(f.Path))
                {
                    deleted++;
                    total -= f.Size;
                }
            }
        }

        return deleted;
    }

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static IEnumerable<string> EnumerateRecordings(string root)
    {
        if (!Directory.Exists(root)) yield break;
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories(root); }
        catch { yield break; }
        foreach (var dir in dirs)
        {
            if (Path.GetFileName(dir).StartsWith('.')) continue;
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(dir); }
            catch { continue; }
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f);
                if (Extensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) yield return f;
            }
        }
    }
}
