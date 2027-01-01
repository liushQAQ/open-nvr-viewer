using System.Globalization;
using System.Text.RegularExpressions;
using OpenNvrViewer.Core.Uniview;

namespace OpenNvrViewer.Core.Playback;

/// <summary>Which vendor playback protocol a camera's recorder speaks.</summary>
public enum PlaybackProtocol
{
    Unsupported = 0,
    /// <summary>Hikvision ISAPI / RTSP track playback (NVR or camera with /Streaming/tracks/&lt;id&gt;).</summary>
    Hikvision = 1,
    /// <summary>Uniview (ULUCU / UNV) NVR RTSP replay (/c&lt;ch&gt;/b&lt;begin&gt;/e&lt;end&gt;/replay/).</summary>
    Uniview = 2,
    /// <summary>Dahua NVR RTSP playback (/cam/playback?channel=..&amp;starttime=..&amp;endtime=..).</summary>
    Dahua = 3
}

/// <summary>A recorded video fragment stored on the NVR / camera. Times are local (PC) time.</summary>
public sealed class RecordSegment
{
    public DateTime Start { get; init; }
    public DateTime End { get; init; }

    /// <summary>RTSP URL reported by the recorder's search API (Hikvision), if any.</summary>
    public string PlaybackUri { get; init; } = "";

    public double DurationSeconds => Math.Max(0, (End - Start).TotalSeconds);
}

/// <summary>
/// Builds recorder-side playback (回放) RTSP URLs for supported vendors and detects which
/// protocol a configured camera uses. The stream comes straight from the NVR's own recordings,
/// nothing is recorded locally.
/// </summary>
public static class NvrPlayback
{
    private static readonly Regex UniviewLiveRx = new(@"/unicast/c(\d+)/", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HikLiveRx = new(@"/Streaming/Channels/(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static PlaybackProtocol Detect(CameraRef cr)
    {
        var cam = cr.Camera;
        var dev = cr.Device;
        if (string.Equals(dev.Mode, "isapi", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cam.StreamSource, "isapi", StringComparison.OrdinalIgnoreCase))
            return PlaybackProtocol.Hikvision;
        if (string.Equals(dev.Mode, "dahua", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cam.StreamSource, "dahua", StringComparison.OrdinalIgnoreCase))
            return PlaybackProtocol.Dahua;
        if (UniviewChannel(cam.MainUri) > 0 || UniviewChannel(cam.SubUri) > 0)
            return PlaybackProtocol.Uniview;
        // A Hikvision NVR reached over ONVIF still exposes /Streaming/Channels/<id>.
        if (HikChannelFromToken(cam.ProfileToken) > 0 || HikChannelFromUri(cam.MainUri) > 0)
            return PlaybackProtocol.Hikvision;
        return PlaybackProtocol.Unsupported;
    }

    /// <summary>1-based recorder channel number for the camera (0 = cannot determine).</summary>
    public static int ChannelOf(CameraRef cr)
    {
        var cam = cr.Camera;
        switch (Detect(cr))
        {
            case PlaybackProtocol.Hikvision:
                var c = HikChannelFromToken(cam.ProfileToken);
                if (c <= 0) c = HikChannelFromUri(cam.MainUri);
                if (c <= 0) c = HikChannelFromUri(cam.SubUri);
                return c;
            case PlaybackProtocol.Uniview:
                var u = UniviewChannel(cam.MainUri);
                if (u <= 0) u = UniviewChannel(cam.SubUri);
                if (u <= 0) u = UniviewClient.ChannelFromProfileToken(cam.ProfileToken);
                if (u <= 0) u = UniviewClient.ChannelFromSourceName(cam.OriginalName);
                return u;
            case PlaybackProtocol.Dahua:
                return int.TryParse((cam.ProfileToken ?? "").Trim(), out var d) && d > 0 ? d : 0;
            default:
                return 0;
        }
    }

    /// <summary>
    /// Full playback RTSP URL (with credentials) for the camera between two local times.
    /// Returns "" when the camera's recorder does not support playback or the channel is unknown.
    /// </summary>
    public static string BuildUrl(CameraRef cr, DateTime startLocal, DateTime endLocal, bool sub = false)
    {
        var proto = Detect(cr);
        var ch = ChannelOf(cr);
        if (proto == PlaybackProtocol.Unsupported || ch <= 0) return "";
        var dev = cr.Device;
        if (endLocal <= startLocal) endLocal = startLocal.AddSeconds(30);
        string url = proto switch
        {
            PlaybackProtocol.Hikvision => BuildHikUrl(dev.Host, dev.RtspPort, ch, sub, startLocal, endLocal),
            PlaybackProtocol.Uniview => BuildUniviewUrl(dev.Host, dev.RtspPort, ch, startLocal, endLocal),
            PlaybackProtocol.Dahua => BuildDahuaUrl(dev.Host, dev.RtspPort, ch, sub, startLocal, endLocal),
            _ => ""
        };
        if (url.Length == 0) return "";
        var pass = CredentialProtector.Unprotect(dev.ProtectedPassword);
        return RtspUrl.WithCredentials(url, dev.Username, pass);
    }

    /// <summary>Hikvision ISAPI track ID for a channel: channel*100 + 1 (main) / + 2 (sub).</summary>
    public static int HikTrackId(int channel, bool sub) => channel * 100 + (sub ? 2 : 1);

    /// <summary>
    /// Hikvision RTSP playback URL (no credentials):
    /// rtsp://host:554/Streaming/tracks/&lt;track&gt;/?starttime=YYYYMMDDThhmmssZ&amp;endtime=...Z
    /// Hikvision NVRs treat these "Z" timestamps as device-local wall-clock time (same clock as
    /// the camera OSD), so values are formatted directly without a UTC offset conversion.
    /// </summary>
    public static string BuildHikUrl(string host, int rtspPort, int channel, bool sub, DateTime startLocal, DateTime endLocal)
    {
        if (channel <= 0) return "";
        var track = HikTrackId(channel, sub);
        var s = startLocal.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var e = endLocal.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        return $"rtsp://{FormatHost(host)}:{Port(rtspPort)}/Streaming/tracks/{track}/?starttime={s}&endtime={e}";
    }

    /// <summary>
    /// Uniview NVR playback URL (no credentials):
    /// rtsp://host:554/c&lt;channel&gt;/b&lt;beginUnix&gt;/e&lt;endUnix&gt;/replay/
    /// </summary>
    public static string BuildUniviewUrl(string host, int rtspPort, int channel, DateTime startLocal, DateTime endLocal)
    {
        if (channel <= 0) return "";
        long b = new DateTimeOffset(startLocal).ToUnixTimeSeconds();
        long e = new DateTimeOffset(endLocal).ToUnixTimeSeconds();
        if (e <= b) e = b + 30;
        return $"rtsp://{FormatHost(host)}:{Port(rtspPort)}/c{channel}/b{b}/e{e}/replay/";
    }

    /// <summary>
    /// Dahua NVR playback URL (no credentials):
    /// rtsp://host:554/cam/playback?channel=&lt;ch&gt;&amp;subtype=&lt;0|1&gt;&amp;starttime=yyyy_MM_dd_HH_mm_ss&amp;endtime=...
    /// Dahua expects device-local wall-clock timestamps.
    /// </summary>
    public static string BuildDahuaUrl(string host, int rtspPort, int channel, bool sub, DateTime startLocal, DateTime endLocal)
    {
        if (channel <= 0) return "";
        var s = startLocal.ToString("yyyy_MM_dd_HH_mm_ss", CultureInfo.InvariantCulture);
        var e = endLocal.ToString("yyyy_MM_dd_HH_mm_ss", CultureInfo.InvariantCulture);
        return $"rtsp://{FormatHost(host)}:{Port(rtspPort)}/cam/playback?channel={channel}&subtype={(sub ? 1 : 0)}&starttime={s}&endtime={e}";
    }

    // ---------------- channel detection helpers ----------------

    /// <summary>Channel from a Uniview live URI: rtsp://ip:554/unicast/c5/s0/live → 5.</summary>
    public static int UniviewChannel(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return 0;
        var m = UniviewLiveRx.Match(uri);
        return m.Success && int.TryParse(m.Groups[1].Value, out var ch) && ch > 0 ? ch : 0;
    }

    /// <summary>ISAPI-style numeric profile token ("14") → 14.</summary>
    public static int HikChannelFromToken(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return 0;
        var t = token.Trim();
        if (t.Contains(':') || t.Contains('/')) return 0;
        return int.TryParse(t, out var ch) && ch > 0 ? ch : 0;
    }

    /// <summary>Channel from a Hikvision live URI: .../Streaming/Channels/1202 → 12.</summary>
    public static int HikChannelFromUri(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri)) return 0;
        var m = HikLiveRx.Match(uri);
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var id) || id <= 0) return 0;
        return id >= 100 ? id / 100 : id;
    }

    private static int Port(int p) => p > 0 ? p : 554;

    private static string FormatHost(string host)
    {
        var h = (host ?? "").Trim();
        return h.Contains(':') && !h.StartsWith("[") ? $"[{h}]" : h;
    }
}
