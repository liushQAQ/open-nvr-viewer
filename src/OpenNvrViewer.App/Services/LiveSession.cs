using System.IO;
using System.Windows.Threading;
using LibVLCSharp.Shared;
using LibVLCSharp.WPF;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Util;

namespace OpenNvrViewer.Services;

/// <summary>
/// One live RTSP playback session bound to a VideoView: auto-reconnect, main/sub switching,
/// snapshots and digital zoom. Must be created and used on the UI thread.
/// </summary>
public sealed class LiveSession : IDisposable
{
    private readonly CameraRef _ref;
    private readonly VideoView _view;
    private readonly VideoFit _fit;
    private MediaPlayer? _player;
    private volatile bool _live;
    private bool _useSub;
    private int _volume;
    private float _zoom = 1f;
    private DispatcherTimer? _reconnectTimer;
    private volatile bool _disposed;
    private volatile int _startGen;
    private bool _playingSeen;
    private bool _voutSeen;
    private volatile bool _frameConfirmed;
    private bool _revealed;
    private bool _probeStarted;
    private DispatcherTimer? _revealTimer;
    private DispatcherTimer? _fallbackRevealTimer;
    private EventHandler<EventArgs>? _hPlaying, _hError, _hEnd;
    private EventHandler<MediaPlayerVoutEventArgs>? _hVout;
    private static readonly object DiagGate = new();

    private static void Diag(string msg)
    {
        var path = Environment.GetEnvironmentVariable("OPENNVR_LIVE_DIAG");
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            lock (DiagGate) File.AppendAllText(path, $"{DateTime.Now:HH:mm:ss.fff} tid={Environment.CurrentManagedThreadId} {msg}\n");
        }
        catch { }
    }

    /// <summary>Status text + color resource key ("MutedBrush" / "OkBrush" / "DangerBrush").</summary>
    public event Action<string, string>? StatusChanged;

    public bool IsLive => _live;
    public bool UseSub => _useSub;
    public MediaPlayer? Player => _player;

    public LiveSession(CameraRef cr, VideoView view)
    {
        _ref = cr;
        _view = view;
        _fit = new VideoFit(view);
    }

    public void Start(bool useSub, int volume)
    {
        if (_disposed) return;
        int gen = ++_startGen;
        _volume = Math.Clamp(volume, 0, 100);
        _useSub = useSub && !string.IsNullOrWhiteSpace(_ref.Camera.SubUri);
        _live = true;
        CancelTimer();
        CancelReveal();
        _playingSeen = _voutSeen = _frameConfirmed = _revealed = false;
        _probeStarted = false;
        Diag($"Start gen={gen} sub={_useSub}");

        // Raise "connecting" BEFORE detaching the old player so the tile's opaque dark
        // spinner veil is already visible. Let WPF render that veil first, then touch the
        // native VLC window on the next dispatcher pass. This removes the white flash when
        // starting, reconnecting or switching main/sub stream.
        StatusChanged?.Invoke(Strings.T("live.status.connecting"), "MutedBrush");
        _view.Dispatcher.BeginInvoke(new Action(() => BeginStart(gen)), DispatcherPriority.Background);
    }

    private void BeginStart(int gen)
    {
        if (_disposed || !_live || gen != _startGen) return;
        DestroyPlayer();
        _zoom = 1f;

        var rtsp = AppState.ResolveRtsp(_ref, _useSub);
        if (string.IsNullOrWhiteSpace(rtsp))
        {
            StatusChanged?.Invoke(Strings.T("live.status.nostream"), "DangerBrush");
            return;
        }

        try
        {
            var player = VlcEngine.NewPlayer();
            player.Volume = _volume;
            var media = VlcEngine.NewLiveMedia(rtsp);
            player.Media = media;
            int myGen = gen;
            _hPlaying = (_, _) => OnPlaying(myGen);
            _hError = (_, _) => OnEncounteredError(myGen);
            _hEnd = (_, _) => OnEndReached(myGen);
            _hVout = (_, _) => OnVout(myGen);
            player.Playing += _hPlaying;
            player.EncounteredError += _hError;
            player.EndReached += _hEnd;
            player.Vout += _hVout;
            _player = player;
            _view.MediaPlayer = player;
            _fit.Attach(player);
            player.Play();
            Diag($"BeginStart gen={gen} attached");
        }
        catch (Exception ex)
        {
            CancelReveal();
            _playingSeen = _voutSeen = _frameConfirmed = _revealed = false;
            _probeStarted = false;
            StatusChanged?.Invoke(Strings.T("live.status.error") + ": " + ex.Message, "DangerBrush");
            ScheduleReconnect();
        }
    }

    public void Stop()
    {
        _live = false;
        _startGen++;
        CancelTimer();
        CancelReveal();
        _playingSeen = _voutSeen = _frameConfirmed = _revealed = false;
        _probeStarted = false;
        DestroyPlayer();
        StatusChanged?.Invoke("", "MutedBrush");
    }

    public void Reconnect()
    {
        if (_disposed || !_live) return;
        Start(_useSub, _volume);
    }

    public void SwitchStream()
    {
        if (_disposed) return;
        if (_useSub && string.IsNullOrWhiteSpace(_ref.Camera.SubUri))
        {
            // no sub stream: stay on main
            Start(false, _volume);
            return;
        }
        Start(!_useSub, _volume);
    }

    public bool TakeSnapshot(string path)
    {
        try
        {
            return _player?.TakeSnapshot(0, path, 0, 0) ?? false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Digital zoom factor 1..8 (1 = fit).</summary>
    public float Zoom
    {
        get => _zoom;
        set
        {
            _zoom = Math.Clamp(value, 1f, 8f);
            try
            {
                if (_player != null) _player.Scale = _zoom <= 1f ? 0f : _zoom;
            }
            catch
            {
                // device may not expose a video output yet
            }
        }
    }

    public void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100);
        try { if (_player != null) _player.Volume = _volume; } catch { }
    }

    private void OnPlaying(int gen)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live || gen != _startGen) return;
            _playingSeen = true;
            Diag($"Playing gen={gen} time={SafeTime(_player)}");
            _fit.Refresh(); // fill the pane: re-assert the aspect override now that the vout exists
            StartFrameProbe(gen);
            StartFallbackReveal(gen);
        }));
    }

    private void OnVout(int gen)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live || gen != _startGen) return;
            _voutSeen = true;
            Diag($"Vout gen={gen} count={SafeVoutCount(_player)}");
            _fit.Refresh();
            StartFrameProbe(gen);
            StartFallbackReveal(gen);
        }));
    }

    private static long SafeTime(MediaPlayer? p)
    {
        try { return p?.Time ?? -1; } catch { return -1; }
    }

    private static uint SafeVoutCount(MediaPlayer? p)
    {
        try { return p?.VoutCount ?? 0; } catch { return 0; }
    }

    /// <summary>
    /// LibVLC's Playing/Vout events fire before the first decoded picture reaches the native
    /// swap chain. Probe the running player with TakeSnapshot (a frame only exists once the
    /// decoder and video output have a real picture) and reveal the tile only after that.
    /// </summary>
    private void StartFrameProbe(int gen)
    {
        if (_probeStarted || _disposed || !_live || gen != _startGen || _frameConfirmed) return;
        var player = _player;
        if (player == null) return;
        _probeStarted = true;
        Diag($"probe begin gen={gen}");
        _ = Task.Run(async () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "OpenNvrViewer_live");
            try { Directory.CreateDirectory(dir); } catch { }
            try
            {
                // Keep probing for as long as this attempt is alive: a heavy main stream or a
                // slow recorder can take tens of seconds to deliver its first picture.
                for (int attempt = 0; IsCurrent(gen) && !_frameConfirmed; attempt++)
                {
                    if (!IsCurrent(gen)) return;
                    if (attempt == 0) await Task.Delay(45).ConfigureAwait(false);
                    else await Task.Delay(140).ConfigureAwait(false);
                    if (!IsCurrent(gen) || _frameConfirmed) return;
                    string img = Path.Combine(dir, $"live_{Environment.ProcessId}_{gen}_{attempt}.jpg");
                    bool requested = false;
                    try { requested = player.TakeSnapshot(0, img, 0, 0); } catch { }
                    if (!requested) { continue; }
                    bool got = false;
                    for (int w = 0; w < 8 && !got; w++)
                    {
                        await Task.Delay(35).ConfigureAwait(false);
                        try
                        {
                            var fi = new FileInfo(img);
                            if (fi.Exists && fi.Length > 4096)
                            {
                                long len = fi.Length;
                                await Task.Delay(25).ConfigureAwait(false);
                                fi.Refresh();
                                if (fi.Exists && fi.Length == len) got = true;
                            }
                        }
                        catch { }
                    }
                    try { if (File.Exists(img)) File.Delete(img); } catch { }
                    if (got)
                    {
                        Diag($"probe frame gen={gen} attempt={attempt}");
                        _ = _view.Dispatcher.BeginInvoke(new Action(() => ConfirmFrame(gen, player)));
                        return;
                    }
                }
                Diag($"probe exhausted gen={gen}");
            }
            catch (Exception ex)
            {
                Diag($"probe ex gen={gen} {ex.GetType().Name}");
            }
        });
    }

    private bool IsCurrent(int gen) => !_disposed && _live && gen == _startGen;

    private void ConfirmFrame(int gen, MediaPlayer player)
    {
        if (_disposed || !_live || gen != _startGen || !ReferenceEquals(_player, player) || _revealed) return;
        _frameConfirmed = true;
        _fallbackRevealTimer?.Stop();
        _fallbackRevealTimer = null;
        Diag($"frame confirmed gen={gen}");
        ScheduleReveal(gen, 70);
    }

    /// <summary>
    /// Safety net for a device whose video output does not support snapshots: once playback
    /// and a vout have both been live for 10s without a snapshot frame, reveal anyway. The
    /// native host is painted black (VideoSurface), so even this path can never flash white.
    /// </summary>
    private void StartFallbackReveal(int gen)
    {
        if (_fallbackRevealTimer != null) return;
        DateTime? bothSince = null;
        var fallback = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _fallbackRevealTimer = fallback;
        fallback.Tick += (_, _) =>
        {
            if (_disposed || !_live || gen != _startGen || _revealed || _frameConfirmed)
            {
                fallback.Stop();
                if (ReferenceEquals(_fallbackRevealTimer, fallback)) _fallbackRevealTimer = null;
                return;
            }
            if (!_playingSeen || !_voutSeen) { bothSince = null; return; }
            bothSince ??= DateTime.UtcNow;
            if ((DateTime.UtcNow - bothSince.Value).TotalMilliseconds < 10000) return;
            fallback.Stop();
            if (ReferenceEquals(_fallbackRevealTimer, fallback)) _fallbackRevealTimer = null;
            Diag($"reveal fallback gen={gen}");
            _frameConfirmed = true;
            ScheduleReveal(gen, 0);
        };
        fallback.Start();
    }

    private void ScheduleReveal(int gen, int delayMs)
    {
        if (_disposed || !_live || gen != _startGen || _revealed || !_frameConfirmed) return;
        if (_revealTimer != null) return;
        var reveal = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(delayMs) };
        _revealTimer = reveal;
        reveal.Tick += (_, _) =>
        {
            reveal.Stop();
            if (ReferenceEquals(_revealTimer, reveal)) _revealTimer = null;
            if (_disposed || !_live || gen != _startGen || _revealed || !_frameConfirmed) return;
            if (!ReferenceEquals(_player, _view.MediaPlayer)) return;
            _revealed = true;
            Diag($"reveal gen={gen} time={SafeTime(_player)}");
            StatusChanged?.Invoke(Strings.T("live.status.playing"), "OkBrush");
        };
        reveal.Start();
    }

    private void OnEncounteredError(int gen)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live || gen != _startGen) return;
            CancelReveal();
            _playingSeen = _voutSeen = _revealed = false;
            StatusChanged?.Invoke(Strings.T("live.status.error"), "DangerBrush");
            ScheduleReconnect();
        }));
    }

    private void OnEndReached(int gen)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live || gen != _startGen) return;
            CancelReveal();
            _playingSeen = _voutSeen = _revealed = false;
            StatusChanged?.Invoke(Strings.T("live.status.nosignal"), "DangerBrush");
            ScheduleReconnect();
        }));
    }

    private void ScheduleReconnect()
    {
        if (_disposed || !_live) return;
        CancelTimer();
        CancelReveal();
        _playingSeen = _voutSeen = _revealed = false;
        StatusChanged?.Invoke(Strings.T("live.status.reconnecting"), "DangerBrush");
        _reconnectTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _reconnectTimer.Tick += (_, _) =>
        {
            CancelTimer();
            if (_disposed || !_live) return;
            Start(_useSub, _volume);
        };
        _reconnectTimer.Start();
    }

    private void CancelReveal()
    {
        _revealTimer?.Stop();
        _revealTimer = null;
        _fallbackRevealTimer?.Stop();
        _fallbackRevealTimer = null;
    }

    private void CancelTimer()
    {
        if (_reconnectTimer != null)
        {
            _reconnectTimer.Stop();
            _reconnectTimer = null;
        }
    }

    private void DestroyPlayer()
    {
        _fit.Detach();
        var p = _player;
        _player = null;
        if (p == null) return;
        try
        {
            if (_hPlaying != null) p.Playing -= _hPlaying;
            if (_hError != null) p.EncounteredError -= _hError;
            if (_hEnd != null) p.EndReached -= _hEnd;
            if (_hVout != null) p.Vout -= _hVout;
        }
        catch { }
        _hPlaying = _hError = _hEnd = null;
        _hVout = null;
        // Detach from the WPF host on the UI thread, then let libvlc stop/dispose on a worker:
        // Stop() blocks until the RTSP session and vout are gone, which froze the window when
        // several tiles were stopped at once (directory switch, page flip, leaving the page).
        try { _view.MediaPlayer = null; } catch { }
        VlcEngine.ReleasePlayer(p);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _live = false;
        _startGen++;
        CancelTimer();
        CancelReveal();
        _fit.Detach();
        DestroyPlayer();
        try { _view.MediaPlayer = null; } catch { }
    }
}
