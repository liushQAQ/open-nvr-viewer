using System.Globalization;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Core.Recording;

/// <summary>Exports clips from recordings (lossless stream copy) and copies whole files.</summary>
public static class ExportService
{
    /// <summary>Cut [startSec, endSec) from an input recording into outputPath using ffmpeg stream copy.</summary>
    public static async Task ExportClipAsync(string ffmpegPath, string ffprobePath, string input,
        double startSec, double endSec, string output, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
            throw new InvalidOperationException("未找到 ffmpeg.exe，请在设置中指定路径");
        if (!File.Exists(input)) throw new FileNotFoundException("录像文件不存在", input);
        if (startSec < 0) startSec = 0;
        if (endSec <= startSec) throw new ArgumentException("结束时间必须大于开始时间");
        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("输出文件不能与源文件相同");

        var dur = (endSec - startSec).ToString("0.###", CultureInfo.InvariantCulture);
        var start = startSec.ToString("0.###", CultureInfo.InvariantCulture);
        var ext = Path.GetExtension(output).ToLowerInvariant();

        var args = new List<string>
        {
            "-hide_banner", "-loglevel", "error", "-y",
            "-ss", start, "-t", dur,
            "-i", input,
            "-map", "0:v:0", "-map", "0:a?",
            "-c", "copy",
            "-avoid_negative_ts", "make_zero"
        };
        if (ext == ".mp4")
        {
            args.Add("-movflags");
            args.Add("+faststart");
            if (!string.IsNullOrEmpty(ffprobePath) && File.Exists(ffprobePath))
            {
                var codec = await Ffprobe.GetVideoCodecAsync(ffprobePath, input, ct).ConfigureAwait(false);
                if (codec == "hevc") { args.Add("-tag:v"); args.Add("hvc1"); }
            }
        }
        args.Add(output);

        var (code, _, err) = await ProcessRunner.RunAsync(ffmpegPath, args, ct).ConfigureAwait(false);
        if (code != 0 || !File.Exists(output))
            throw new IOException($"导出失败：{err.Trim()}");
    }

    public static Task SaveCopyAsync(string input, string output, CancellationToken ct = default)
    {
        if (!File.Exists(input)) throw new FileNotFoundException("录像文件不存在", input);
        if (string.Equals(Path.GetFullPath(input), Path.GetFullPath(output), StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("输出文件不能与源文件相同");
        return Task.Run(() => File.Copy(input, output, true), ct);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        double kb = bytes / 1024d;
        if (kb < 1024) return $"{kb:0.0} KB";
        double mb = kb / 1024d;
        if (mb < 1024) return $"{mb:0.0} MB";
        return $"{mb / 1024d:0.00} GB";
    }
}
