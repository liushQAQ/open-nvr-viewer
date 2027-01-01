using System.Diagnostics;
using System.IO;
using LibVLCSharp.Shared;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Isapi;
using OpenNvrViewer.Core.Playback;

namespace OpenNvrViewer.Services;

public sealed record ClipDownloadRequest(
    CameraRef Camera,
    PlaybackProtocol Protocol,
    int Channel,
    DateTime Start,
    DateTime End);

public sealed record ClipDownloadResult(string FilePath, long Bytes);

public sealed record ClipDownloadProgress(
    long BytesReceived,
    long TotalBytes,
    double Fraction,
    TimeSpan Elapsed,
    TimeSpan RequestedDuration);

/// <summary>
/// Saves a recording interval from the NVR to a local file.
/// Hikvision uses the recorder's native ISAPI HTTP download (fast, exact MPEG-PS clip).
/// Uniview / Dahua stream the recorder's RTSP playback channel into an MPEG-TS file.
/// The download time window is always expressed in recorder-local wall-clock time, matching
/// the timestamp burned into the camera picture (OSD).
/// </summary>
public static class PlaybackDownloadService
{
    public static string DownloadsFolder => Path.Combine(AppState.RecordingRoot, "Downloads");

    public static string BuildFilePath(CameraRef cam, DateTime start, DateTime end, string extension)
    {
        var name = $"{PathUtil.SafeName(cam.Camera.Name, 30)}_{start:yyyyMMdd_HHmmss}-{end:yyyyMMdd_HHmmss}";
        var dir = DownloadsFolder;
        var path = Path.Combine(dir, name + extension);
        for (int i = 2; File.Exists(path) && i < 1000; i++)
            path = Path.Combine(dir, $"{name}_{i}{extension}");
        return path;
    }

    public static async Task<ClipDownloadResult> DownloadAsync(
        ClipDownloadRequest req,
        Action<ClipDownloadProgress>? onProgress,
        CancellationToken ct)
    {
        if (req.Start >= req.End)
            throw new InvalidOperationException(Strings.T("pb.dl.badRange"));
        if (req.Channel <= 0 || req.Protocol == PlaybackProtocol.Unsupported)
            throw new InvalidOperationException(Strings.T("pb.dl.unsupported"));

        Directory.CreateDirectory(DownloadsFolder);
        return req.Protocol switch
        {
            PlaybackProtocol.Hikvision => await DownloadHikAsync(req, onProgress, ct).ConfigureAwait(false),
            _ => await DownloadRtspAsync(req, onProgress, ct).ConfigureAwait(false)
        };
    }

    private static async Task<ClipDownloadResult> DownloadHikAsync(
        ClipDownloadRequest req, Action<ClipDownloadProgress>? onProgress, CancellationToken ct)
    {
        var cam = req.Camera;
        var dev = cam.Device;
        var pass = CredentialProtector.Unprotect(dev.ProtectedPassword);
        bool useSub = false;
        using (var isapi = new IsapiClient(dev.Host, dev.HttpPort, dev.RtspPort, dev.UseHttps,
                   dev.Username, pass, 12))
        {
            // Verify the requested span contains recordings and find out whether the channel's
            // recordings live on the main or the sub track (same fallback rule as playback).
            var segs = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(req.Channel, false),
                req.Start, req.End, 100, 8, ct).ConfigureAwait(false);
            if (!segs.Any(s => s.End > req.Start && s.Start < req.End))
            {
                try
                {
                    var sub = await isapi.SearchRecordingsAsync(NvrPlayback.HikTrackId(req.Channel, true),
                        req.Start, req.End, 100, 8, ct).ConfigureAwait(false);
                    if (sub.Any(s => s.End > req.Start && s.Start < req.End))
                    {
                        segs = sub;
                        useSub = true;
                    }
                }
                catch { /* keep the original empty result */ }
            }
            if (!segs.Any(s => s.End > req.Start && s.Start < req.End))
                throw new InvalidOperationException(Strings.T("pb.dl.noRecording"));
        }

        var uri = NvrPlayback.BuildHikUrl(dev.Host, dev.RtspPort, req.Channel, useSub, req.Start, req.End);
        if (uri.Length == 0)
            throw new InvalidOperationException(Strings.T("pb.dl.unsupported"));
        var dest = BuildFilePath(cam, req.Start, req.End, ".mpg");
        var duration = req.End - req.Start;
        var sw = Stopwatch.StartNew();
        using var isapiDl = new IsapiClient(dev.Host, dev.HttpPort, dev.RtspPort, dev.UseHttps,
            dev.Username, pass, 12);
        long bytes = await isapiDl.DownloadRecordingAsync(uri, dest, (written, total) =>
        {
            double frac = total > 0 ? Math.Clamp((double)written / total, 0, 1) : -1;
            onProgress?.Invoke(new ClipDownloadProgress(written, total, frac, sw.Elapsed, duration));
        }, ct).ConfigureAwait(false);
        onProgress?.Invoke(new ClipDownloadProgress(bytes, bytes, 1, sw.Elapsed, duration));
        return new ClipDownloadResult(dest, bytes);
    }

    private static async Task<ClipDownloadResult> DownloadRtspAsync(
        ClipDownloadRequest req, Action<ClipDownloadProgress>? onProgress, CancellationToken ct)
    {
        var url = NvrPlayback.BuildUrl(req.Camera, req.Start, req.End, false);
        if (url.Length == 0)
            throw new InvalidOperationException(Strings.T("pb.dl.unsupported"));

        var dest = BuildFilePath(req.Camera, req.Start, req.End, ".ts");
        var temp = Path.Combine(Path.GetTempPath(), $"OpenNvrViewer_dl_{Guid.NewGuid():N}.ts");
        var soutDst = temp.Replace('\\', '/');
        var duration = req.End - req.Start;
        var sw = Stopwatch.StartNew();

        // Make sure the native LibVLC libraries are initialised before creating a private instance
        // for the headless stream dump (dummy video/audio output, no window is ever shown).
        _ = VlcEngine.Instance;

        LibVLC? vlc = null;
        Media? media = null;
        MediaPlayer? mp = null;
        var ended = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<EventArgs>? hEnd = null, hErr = null, hPlaying = null;
        try
        {
            vlc = new LibVLC("--no-video-title-show", "--no-osd", "--no-snapshot-preview", "--quiet",
                "--vout=dummy", "--aout=dummy");
            media = new Media(vlc, url, FromType.FromLocation);
            media.AddOption(":rtsp-tcp");
            media.AddOption(":no-audio");
            media.AddOption(":no-video-title-show");
            media.AddOption(":network-caching=500");
            media.AddOption(":clock-jitter=0");
            media.AddOption(":clock-synchro=0");
            media.AddOption(":sout=#std{access=file,mux=ts,dst=" + soutDst + "}");
            media.AddOption(":sout-keep");

            mp = new MediaPlayer(vlc);
            hEnd = (_, _) => ended.TrySetResult(true);
            hErr = (_, _) => failed.TrySetResult(true);
            hPlaying = (_, _) => started.TrySetResult(true);
            mp.EndReached += hEnd;
            mp.EncounteredError += hErr;
            mp.Playing += hPlaying;
            mp.Play(media);

            var lastReport = 0L;
            DateTime? playingAt = null;
            while (true)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);

                if (ended.Task.IsCompleted)
                    break;
                if (failed.Task.IsCompleted)
                    throw new InvalidOperationException(Strings.T("pb.noData"));

                var elapsed = sw.Elapsed;
                if (!started.Task.IsCompleted && elapsed.TotalSeconds > 15)
                    throw new InvalidOperationException(Strings.T("pb.noData"));
                if (started.Task.IsCompleted && playingAt == null)
                    playingAt = DateTime.UtcNow;

                if (playingAt != null && DateTime.UtcNow - playingAt.Value > duration + TimeSpan.FromSeconds(20))
                {
                    // Some recorders keep an RTSP session open after the requested end time.
                    break;
                }

                if (elapsed.TotalMilliseconds - lastReport >= 200)
                {
                    lastReport = (long)elapsed.TotalMilliseconds;
                    long size = 0;
                    try { size = new FileInfo(temp).Length; } catch { }
                    double frac = -1;
                    if (playingAt != null && duration.TotalSeconds > 0)
                        frac = Math.Clamp((DateTime.UtcNow - playingAt.Value).TotalSeconds / duration.TotalSeconds, 0, 0.99);
                    onProgress?.Invoke(new ClipDownloadProgress(size, -1, frac, elapsed, duration));
                }

                await Task.WhenAny(ended.Task, failed.Task, Task.Delay(200, ct)).ConfigureAwait(false);
            }

            if (failed.Task.IsCompleted && !ended.Task.IsCompleted)
                throw new InvalidOperationException(Strings.T("pb.noData"));

            // Stop and dispose completely so the sout file handle is flushed before moving it.
            var player = mp;
            mp = null;
            await Task.Run(() =>
            {
                try { player.Stop(); } catch { }
                try { player.Dispose(); } catch { }
            }).ConfigureAwait(false);
            try { media.Dispose(); } catch { }
            media = null;
            try { vlc.Dispose(); } catch { }
            vlc = null;

            long len = 0;
            for (int i = 0; i < 10; i++)
            {
                try { if (File.Exists(temp)) len = new FileInfo(temp).Length; } catch { }
                if (len > 1024) break;
                await Task.Delay(100).ConfigureAwait(false);
            }
            if (len <= 1024)
                throw new InvalidOperationException(Strings.T("pb.dl.noRecording"));

            for (int i = 0; i < 8; i++)
            {
                try
                {
                    File.Move(temp, dest, true);
                    break;
                }
                catch (IOException) when (i < 7)
                {
                    await Task.Delay(150).ConfigureAwait(false);
                }
            }
            onProgress?.Invoke(new ClipDownloadProgress(len, len, 1, sw.Elapsed, duration));
            return new ClipDownloadResult(dest, len);
        }
        finally
        {
            if (mp != null)
            {
                try { await Task.Run(() => { try { mp.Stop(); } catch { } try { mp.Dispose(); } catch { } }); } catch { }
            }
            try { media?.Dispose(); } catch { }
            try { vlc?.Dispose(); } catch { }
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
        }
    }
}
