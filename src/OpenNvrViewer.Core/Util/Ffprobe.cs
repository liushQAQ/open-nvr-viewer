using System.Globalization;

namespace OpenNvrViewer.Core.Util;

public static class Ffprobe
{
    public static async Task<double> GetDurationAsync(string ffprobePath, string file, CancellationToken ct = default)
    {
        var (code, stdout, _) = await ProcessRunner.RunAsync(ffprobePath, new[]
        {
            "-v", "error", "-show_entries", "format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", file
        }, ct, 15000).ConfigureAwait(false);
        if (code != 0) return 0;
        return double.TryParse(stdout.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
    }

    public static async Task<string> GetVideoCodecAsync(string ffprobePath, string file, CancellationToken ct = default)
    {
        var (code, stdout, _) = await ProcessRunner.RunAsync(ffprobePath, new[]
        {
            "-v", "error", "-select_streams", "v:0",
            "-show_entries", "stream=codec_name",
            "-of", "default=noprint_wrappers=1:nokey=1", file
        }, ct, 15000).ConfigureAwait(false);
        return code == 0 ? stdout.Trim().ToLowerInvariant() : "";
    }
}
