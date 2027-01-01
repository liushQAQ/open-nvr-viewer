using LibVLCSharp.Shared;

namespace OpenNvrViewer;

/// <summary>Single shared LibVLC instance for live view and playback.</summary>
public static class VlcEngine
{
    private static readonly object Gate = new();
    private static LibVLC? _libvlc;
    public static string? InitError { get; private set; }

    public static LibVLC Instance
    {
        get
        {
            if (_libvlc != null) return _libvlc;
            lock (Gate)
            {
                if (_libvlc != null) return _libvlc;
                try
                {
                    LibVLCSharp.Shared.Core.Initialize();
                }
                catch (Exception ex)
                {
                    InitError = ex.Message;
                }
                // --no-osd / --no-snapshot-preview must be instance-level vout options:
                // MediaPlayer.TakeSnapshot (pause freeze frame + snapshot button) otherwise draws a
                // thumbnail and the temp file path across the top of the video for a second.
                _libvlc = new LibVLC(
                    "--no-video-title-show",
                    "--no-osd",
                    "--no-snapshot-preview",
                    "--quiet");
                return _libvlc;
            }
        }
    }

    public static MediaPlayer NewPlayer(bool muted = true)
    {
        var player = new MediaPlayer(Instance);
        if (muted) player.Volume = 0;
        return player;
    }

    public static Media NewLiveMedia(string rtspUrlWithCredentials)
    {
        var media = new Media(Instance, rtspUrlWithCredentials, FromType.FromLocation);
        media.AddOption(":rtsp-tcp");
        // Low-footprint live profile (survey cameras are muted anyway):
        // - no audio pipeline at all
        // - single decoder thread + tiny caches instead of libvlc's defaults
        // - drop frames instead of queueing when the PC falls behind
        media.AddOption(":no-audio");
        // Software decode for live tiles: with D3D11VA every LibVLC player keeps its own hardware
        // surface pool sized to the stream, which measured ~70 MB per tile. These low-bitrate
        // sub streams decode in software at the same CPU cost, so forcing software decode cut the
        // 9-tile footprint from ~810 MB to ~560 MB working set.
        media.AddOption(":avcodec-hw=none");
        media.AddOption(":avcodec-threads=1");
        media.AddOption(":network-caching=300");
        media.AddOption(":live-caching=300");
        media.AddOption(":clock-jitter=0");
        media.AddOption(":clock-synchro=0");
        media.AddOption(":drop-late-frames");
        media.AddOption(":skip-frames");
        media.AddOption(":no-osd");
        // Experimental override (undocumented, for field tuning): OPENNVR_VLC_EXTRA=":foo;:bar".
        var extra = Environment.GetEnvironmentVariable("OPENNVR_VLC_EXTRA");
        if (!string.IsNullOrWhiteSpace(extra))
        {
            foreach (var opt in extra.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                media.AddOption(opt.StartsWith(':') ? opt : ":" + opt);
        }
        return media;
    }

    /// <summary>
    /// Recorder-side playback stream (NVR RTSP track replay). Same low-footprint profile as live:
    /// RTSP over TCP so the NVR's RTP stream is not broken by Wi-Fi/UDP loss, no audio pipeline.
    /// </summary>
    public static Media NewPlaybackMedia(string rtspUrlWithCredentials)
    {
        var media = new Media(Instance, rtspUrlWithCredentials, FromType.FromLocation);
        media.AddOption(":rtsp-tcp");
        media.AddOption(":no-audio");
        media.AddOption(":avcodec-threads=1");
        media.AddOption(":network-caching=500");
        media.AddOption(":clock-jitter=0");
        media.AddOption(":clock-synchro=0");
        media.AddOption(":no-osd");
        return media;
    }

    public static Media NewFileMedia(string path)
    {
        return new Media(Instance, path, FromType.FromPath);
    }

    private static readonly List<Task> PendingRelease = new();

    /// <summary>
    /// Tears a player down off the UI thread. <c>MediaPlayer.Stop()</c> blocks until the RTSP
    /// session and video output are shut down, which used to freeze the window for a moment on
    /// every page / directory switch (several players stopping one after another).
    /// </summary>
    public static void ReleasePlayer(MediaPlayer player)
    {
        Task t;
        try
        {
            t = Task.Run(() =>
            {
                try { player.Stop(); } catch { }
                try { var m = player.Media; player.Media = null; m?.Dispose(); } catch { }
                try { player.Dispose(); } catch { }
            });
        }
        catch
        {
            try { player.Dispose(); } catch { }
            return;
        }
        lock (Gate)
        {
            PendingRelease.RemoveAll(x => x.IsCompleted);
            PendingRelease.Add(t);
        }
    }

    public static void Shutdown()
    {
        try
        {
            Task[] pending;
            lock (Gate) pending = PendingRelease.ToArray();
            if (pending.Length > 0) Task.WaitAll(pending, 2500);
        }
        catch { }
        try { _libvlc?.Dispose(); } catch { }
        _libvlc = null;
    }
}
