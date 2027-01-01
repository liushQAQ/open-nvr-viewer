namespace OpenNvrViewer.Core.Util;

/// <summary>Locates ffmpeg.exe / ffprobe.exe: explicit setting → app folder → PATH.</summary>
public static class ToolLocator
{
    public static string? FindFfmpeg(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var c = configured.Trim().Trim('"');
            if (File.Exists(c)) return c;
        }

        var baseDir = AppContext.BaseDirectory;
        var local = new[]
        {
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg", "bin", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(baseDir, "bin", "ffmpeg.exe")
        };
        foreach (var c in local) if (File.Exists(c)) return c;

        return FindInPath("ffmpeg");
    }

    public static string? FindFfprobe(string? ffmpegPath)
    {
        if (!string.IsNullOrWhiteSpace(ffmpegPath))
        {
            var dir = Path.GetDirectoryName(ffmpegPath);
            if (!string.IsNullOrEmpty(dir))
            {
                var sibling = Path.Combine(dir, "ffprobe.exe");
                if (File.Exists(sibling)) return sibling;
            }
        }
        return FindInPath("ffprobe");
    }

    private static string? FindInPath(string exeName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim().Trim('"'), exeName + ".exe");
                if (File.Exists(full)) return full;
            }
            catch
            {
                // ignore invalid PATH entries
            }
        }
        return null;
    }
}
