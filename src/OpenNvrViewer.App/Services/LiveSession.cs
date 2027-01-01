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
    private bool _live;
    private bool _useSub;
    private int _volume;
    private float _zoom = 1f;
    private DispatcherTimer? _reconnectTimer;
    private bool _disposed;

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
        _volume = Math.Clamp(volume, 0, 100);
        _useSub = useSub && !string.IsNullOrWhiteSpace(_ref.Camera.SubUri);
        _live = true;
        CancelTimer();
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
            player.Playing += OnPlaying;
            player.EncounteredError += OnEncounteredError;
            player.EndReached += OnEndReached;
            _player = player;
            _view.MediaPlayer = player;
            _fit.Attach(player);
            StatusChanged?.Invoke(Strings.T("live.status.connecting"), "MutedBrush");
            player.Play();
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke(Strings.T("live.status.error") + ": " + ex.Message, "DangerBrush");
            ScheduleReconnect();
        }
    }

    public void Stop()
    {
        _live = false;
        CancelTimer();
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

    private void OnPlaying(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live) return;
            _fit.Refresh(); // fill the pane: re-assert the aspect override now that the vout exists
            StatusChanged?.Invoke(Strings.T("live.status.playing"), "OkBrush");
        }));
    }

    private void OnEncounteredError(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live) return;
            StatusChanged?.Invoke(Strings.T("live.status.error"), "DangerBrush");
            ScheduleReconnect();
        }));
    }

    private void OnEndReached(object? sender, EventArgs e)
    {
        if (_disposed) return;
        _view.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed || !_live) return;
            StatusChanged?.Invoke(Strings.T("live.status.nosignal"), "DangerBrush");
            ScheduleReconnect();
        }));
    }

    private void ScheduleReconnect()
    {
        if (_disposed || !_live) return;
        CancelTimer();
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
            p.Playing -= OnPlaying;
            p.EncounteredError -= OnEncounteredError;
            p.EndReached -= OnEndReached;
        }
        catch { }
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
        CancelTimer();
        _fit.Detach();
        DestroyPlayer();
        try { _view.MediaPlayer = null; } catch { }
    }
}
