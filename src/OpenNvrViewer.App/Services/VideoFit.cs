using System.Windows;
using System.Windows.Threading;
using LibVLCSharp.Shared;

namespace OpenNvrViewer.Services;

/// <summary>
/// Fills the whole host pane with the video: overrides the player's display aspect ratio with the
/// pane's width:height, so VLC stretches the picture edge to edge instead of letterboxing /
/// pillarboxing it, and keeps that in sync when the pane is resized or a video output (re)starts.
/// </summary>
public sealed class VideoFit
{
    private readonly FrameworkElement _host;
    private readonly DispatcherTimer _debounce;
    private MediaPlayer? _player;
    private string _applied = "";

    public VideoFit(FrameworkElement host)
    {
        _host = host;
        _debounce = new DispatcherTimer(DispatcherPriority.Render, host.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _debounce.Tick += (_, _) =>
        {
            _debounce.Stop();
            Apply();
        };
        _host.SizeChanged += OnHostSizeChanged;
    }

    /// <summary>Bind to a freshly created player (call again after replacing the player).</summary>
    public void Attach(MediaPlayer? player)
    {
        _player = player;
        _applied = "";
        Apply();
    }

    /// <summary>Force a re-apply once the video output is up (VLC can drop the override on (re)start).</summary>
    public void Refresh()
    {
        _applied = "";
        Apply();
    }

    public void Detach()
    {
        _debounce.Stop();
        _player = null;
        _applied = "";
    }

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Coalesce the flood of SizeChanged events during a window drag into one aspect update.
        _debounce.Stop();
        _debounce.Start();
    }

    private void Apply()
    {
        var player = _player;
        var w = _host.ActualWidth;
        var h = _host.ActualHeight;
        if (player == null || w < 2 || h < 2) return;
        var aspect = $"{Math.Max(1, (int)Math.Round(w))}:{Math.Max(1, (int)Math.Round(h))}";
        if (aspect == _applied) return;
        try
        {
            player.AspectRatio = aspect;
            _applied = aspect;
        }
        catch
        {
            // No video output yet — Refresh() retries as soon as "Playing" fires.
        }
    }
}
