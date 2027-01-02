using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using LibVLCSharp.WPF;
using OpenNvrViewer.Core;
using OpenNvrViewer.Core.Util;
using OpenNvrViewer.Services;

namespace OpenNvrViewer.Views;

/// <summary>A camera tile in the live view: video + compact control buttons.</summary>
public sealed class CameraTile : Border
{
    private const string DragFormat = "OpenNvrViewer.CameraId";
    private const int DragHoldMilliseconds = 600;
    private const double DragMoveTolerance = 14;

    private readonly CameraRef _ref;
    private readonly int _volume;
    private readonly VideoView _videoView = new();
    private readonly Grid _videoHost = new();
    private readonly TextBlock _nameText;
    private readonly TextBlock _statusText;
    private readonly TextBlock _zoomText;
    private readonly TextBlock _placeholder;
    private readonly Ellipse _dot;
    private readonly Button _btnPlay, _btnStream, _btnSnap, _btnFloat, _btnFull, _btnHide, _btnReconnect, _btnMore, _btnFav;
    private readonly Grid _loadingOverlay;
    private readonly TextBlock _loadingText;
    private readonly LiveSession _session;
    private Popup? _morePopup;
    private bool _selected;
    private bool _focusMode;
    private bool _dragEnabled = true;
    private bool _zoomEnabled;
    private bool _highQualityView;
    private bool? _pollUseMain;
    private float _zoom = 1f;
    private readonly DispatcherTimer _dragHoldTimer;
    private int _dragStartX;
    private int _dragStartY;
    private int _dragTolerancePx;
    private bool _dragArmed;
    private bool _dragging;
    private bool _dropTarget;
    private bool _disposed;
    private bool _wantLive;
    private bool _pendingStart;

    public CameraConfig Camera => _ref.Camera;
    public DeviceConfig Device => _ref.Device;
    public bool IsLive => _session.IsLive;

    public event Action<CameraTile>? SelectRequested;
    public event Action? LayoutChanged;
    public event Action<CameraTile>? FullscreenRequested;
    public event Action<string>? DropRequested; // source camera id dropped onto this tile
    public event Action<CameraTile>? DragHovered;
    public event Action<CameraTile>? DragLeft;
    public event Action<CameraTile>? DragEnded;
    public event Action<CameraTile, string, string>? StatusUpdated;
    public event Action? FavoriteChanged;

    public CameraTile(CameraRef cr, int volume)
    {
        _ref = cr;
        _volume = volume;
        _dragHoldTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(DragHoldMilliseconds)
        };
        _dragHoldTimer.Tick += (_, _) => TryBeginDragHold();

        Background = Ui.Res("PanelBrush");
        BorderBrush = Ui.Res("LineBrush");
        BorderThickness = new Thickness(1.5);
        CornerRadius = new CornerRadius(8);
        Margin = new Thickness(4);
        ClipToBounds = true;
        AllowDrop = true;
        Cursor = Cursors.Arrow;

        _session = new LiveSession(cr, _videoView);
        _session.StatusChanged += OnSessionStatus;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        Child = root;

        // ---------- header ----------
        var header = new Border
        {
            Background = Ui.Res("PanelBrush"),
            Padding = new Thickness(7, 3, 7, 3),
            CornerRadius = new CornerRadius(7, 7, 0, 0),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Cursor = Cursors.Arrow,
            ToolTip = Strings.T("live.tip.drag")
        };
        var hsp = new StackPanel();

        var topRow = new DockPanel { LastChildFill = true };
        var statusSp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _dot = new Ellipse { Width = 8, Height = 8, Fill = Ui.Res("MutedBrush"), VerticalAlignment = VerticalAlignment.Center };
        _statusText = Ui.Txt(Strings.T("live.status.connecting"), 11, "MutedBrush");
        _statusText.Margin = new Thickness(4, 0, 0, 0);
        _zoomText = Ui.Txt("", 11, "AccentBrush", true);
        _zoomText.Margin = new Thickness(6, 0, 0, 0);
        _zoomText.Visibility = Visibility.Collapsed;
        statusSp.Children.Add(_dot);
        statusSp.Children.Add(_statusText);
        statusSp.Children.Add(_zoomText);
        DockPanel.SetDock(statusSp, Dock.Right);
        _nameText = Ui.Txt(cr.Camera.Name, 13, "TextBrush", true);
        _nameText.Margin = new Thickness(0, 0, 8, 0);
        var grip = Ui.Txt("⋮⋮", 12, "MutedBrush");
        grip.Margin = new Thickness(0, 0, 6, 0);
        grip.Cursor = Cursors.Arrow;
        grip.ToolTip = Strings.T("live.tip.drag");
        topRow.Children.Add(statusSp);
        topRow.Children.Add(grip);
        topRow.Children.Add(_nameText);
        hsp.Children.Add(topRow);

        var btnRow = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        _btnPlay = MakeTileButton(Strings.T("live.btn.play"), Strings.T("live.tip.play"), (_, _) => OnPlayPauseClick());
        _btnStream = MakeTileButton("主", Strings.T("live.tip.stream"), (_, _) => OnStreamClick());
        _btnSnap = MakeTileButton("抓", Strings.T("live.tip.snapshot"), (_, _) => Snapshot());
        _btnFull = MakeTileButton("全", Strings.T("live.tip.fullscreen"), (_, _) => FullscreenRequested?.Invoke(this));
        _btnMore = MakeTileButton("⋯", Strings.T("live.tip.more"), (_, _) => ToggleMorePopup());
        _btnFloat = MakeTileButton(Strings.T("live.menu.float"), Strings.T("live.tip.float"), (_, _) => { CloseMorePopup(); OpenFloating(); });
        _btnHide = MakeTileButton(Strings.T("live.menu.hide"), Strings.T("live.tip.hide"), OnHideClick);
        _btnReconnect = MakeTileButton(Strings.T("live.menu.reconnect"), Strings.T("live.tip.reconnect"), (_, _) => { CloseMorePopup(); OnReconnectClick(); });
        _btnFav = MakeTileButton(Strings.T("live.menu.favAdd"), Strings.T("live.menu.favAdd"), OnFavoriteClick);
        btnRow.Children.Add(_btnPlay);
        btnRow.Children.Add(_btnStream);
        btnRow.Children.Add(_btnSnap);
        btnRow.Children.Add(_btnFull);
        btnRow.Children.Add(_btnMore);
        hsp.Children.Add(btnRow);

        header.Child = hsp;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        // ---------- video ----------
        _videoHost.Background = Ui.Res("VideoBgBrush");
        _placeholder = new TextBlock
        {
            Text = Strings.T("live.status.connecting"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        _videoHost.Children.Add(_placeholder);

        _loadingText = new TextBlock
        {
            Text = Strings.T("live.status.connecting"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        _loadingOverlay = VideoOverlay.Veil(30, _loadingText);

        // Native VLC host defaults to a white background and sits in its own airspace window.
        // Give it the dark video background and an opaque dark spinner veil in ForegroundWindow
        // (Content), so connecting/switching never flashes white.
        _videoView.Background = Ui.Res("VideoBgBrush");
        VideoOverlay.Show(_videoView, _loadingOverlay);
        _videoView.Visibility = Visibility.Collapsed;
        _videoHost.Children.Add(_videoView);
        _videoHost.MouseLeftButtonDown += (_, e) =>
        {
            SelectRequested?.Invoke(this);
            if (e.ClickCount == 2)
            {
                CancelDragArm();
                HandleDoubleClick();
                e.Handled = true;
                return;
            }
            ArmDragHold();
            e.Handled = true;
        };
        _videoHost.MouseMove += (_, _) => CheckDragMove();
        _videoHost.MouseLeftButtonUp += (_, _) => CancelDragArm();
        _videoHost.MouseWheel += (_, e) =>
        {
            if (TryHandleWheel(e)) e.Handled = true;
        };
        VideoOverlay.HookInput(_videoView, win =>
        {
            win.Cursor = Cursors.Arrow;
            win.PreviewMouseLeftButtonDown += (_, e) =>
            {
                SelectRequested?.Invoke(this);
                if (e.ClickCount == 2)
                {
                    CancelDragArm();
                    HandleDoubleClick();
                    e.Handled = true;
                    return;
                }
                ArmDragHold();
            };
            win.PreviewMouseMove += (_, _) => CheckDragMove();
            win.PreviewMouseLeftButtonUp += (_, _) => CancelDragArm();
            win.PreviewMouseWheel += (_, e) =>
            {
                if (TryHandleWheel(e)) e.Handled = true;
            };
        });

        Grid.SetRow(_videoHost, 1);
        root.Children.Add(_videoHost);

        // ---------- tile-level events ----------
        MouseLeftButtonDown += (_, e) =>
        {
            SelectRequested?.Invoke(this);
            if (e.ClickCount == 2)
            {
                CancelDragArm();
                HandleDoubleClick();
                return;
            }
            ArmDragHold();
        };
        header.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (IsInsideButton(e.OriginalSource as DependencyObject)) return;
            SelectRequested?.Invoke(this);
            if (e.ClickCount == 2)
            {
                CancelDragArm();
                HandleDoubleClick();
                e.Handled = true;
                return;
            }
            ArmDragHold();
            e.Handled = true;
        };
        header.PreviewMouseLeftButtonUp += (_, _) => CancelDragArm();
        header.PreviewMouseMove += (_, _) => CheckDragMove();
        GiveFeedback += OnGiveFeedback;
        DragOver += (_, e) =>
        {
            string? src = e.Data.GetDataPresent(DragFormat) ? e.Data.GetData(DragFormat) as string : null;
            bool ok = !string.IsNullOrEmpty(src) && src != Camera.Id;
            e.Effects = ok ? DragDropEffects.Move : DragDropEffects.None;
            if (ok) DragHovered?.Invoke(this);
            e.Handled = true;
        };
        DragLeave += (_, _) => DragLeft?.Invoke(this);
        Drop += (_, e) =>
        {
            if (e.Data.GetDataPresent(DragFormat) &&
                e.Data.GetData(DragFormat) is string src &&
                !string.IsNullOrEmpty(src) && src != Camera.Id)
            {
                DropRequested?.Invoke(src);
            }
            DragLeft?.Invoke(this);
            e.Handled = true;
        };

        ApplyButtonStates();
        UpdateName();
    }

    private Button MakeTileButton(string text, string tooltip, RoutedEventHandler onClick)
    {
        var b = Ui.Btn(text, "TileButton", tooltip);
        b.Click += onClick;
        return b;
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    private static void OnGiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        // Keep the normal pointer during the whole drag instead of the system move/cross cursor.
        e.UseDefaultCursors = false;
        Mouse.SetCursor(Cursors.Arrow);
        e.Handled = true;
    }

    /// <summary>
    /// Arm a long-press: the tile only starts dragging after the left button has been held
    /// still for DragHoldMilliseconds. Hovering or moving across a tile never starts a drag.
    /// </summary>
    private void ArmDragHold()
    {
        if (!_dragEnabled || _dragging) return;
        if (!GetCursorPos(out CursorPoint point)) return;
        _dragStartX = point.X;
        _dragStartY = point.Y;
        double scale = 1.0;
        try { scale = Math.Max(1.0, VisualTreeHelper.GetDpi(this).DpiScaleX); } catch { }
        _dragTolerancePx = Math.Max(6, (int)Math.Round(DragMoveTolerance * scale));
        _dragArmed = true;
        _dragHoldTimer.Stop();
        _dragHoldTimer.Start();
    }

    private void CancelDragArm()
    {
        _dragArmed = false;
        _dragHoldTimer.Stop();
    }

    private void CheckDragMove()
    {
        if (!_dragArmed || _dragging) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            CancelDragArm();
            return;
        }
        if (!GetCursorPos(out CursorPoint point)) return;
        double dx = point.X - _dragStartX;
        double dy = point.Y - _dragStartY;
        if (dx * dx + dy * dy > _dragTolerancePx * _dragTolerancePx) CancelDragArm();
    }

    private void TryBeginDragHold()
    {
        _dragHoldTimer.Stop();
        if (!_dragArmed || _dragging || !_dragEnabled) return;
        if (Mouse.LeftButton != MouseButtonState.Pressed)
        {
            _dragArmed = false;
            return;
        }
        if (!GetCursorPos(out CursorPoint point))
        {
            _dragArmed = false;
            return;
        }
        double dx = point.X - _dragStartX;
        double dy = point.Y - _dragStartY;
        if (dx * dx + dy * dy > _dragTolerancePx * _dragTolerancePx)
        {
            _dragArmed = false;
            return;
        }
        _dragArmed = false;
        BeginDrag();
    }

    private void BeginDrag()
    {
        if (_dragging) return;
        _dragging = true;
        TileDragGhost? ghost = null;
        try
        {
            ghost = TileDragGhost.ShowFor(Window.GetWindow(this), Camera.Name);
            Mouse.OverrideCursor = Cursors.Arrow;
            DragDrop.DoDragDrop(this, new DataObject(DragFormat, Camera.Id), DragDropEffects.Move);
        }
        catch { }
        finally
        {
            if (ghost != null)
            {
                ghost.EndTracking();
                try { ghost.Close(); } catch { }
            }
            Mouse.OverrideCursor = null;
            _dragging = false;
            DragEnded?.Invoke(this);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    private void OnSessionStatus(string text, string colorKey)
    {
        if (_disposed) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnSessionStatus(text, colorKey)));
            return;
        }
        if (text == Strings.T("live.status.connecting") && _zoom > 1.01f)
        {
            _zoom = 1f;
            UpdateZoomBadge();
        }
        _statusText.Text = text;
        _statusText.Foreground = Ui.Res(colorKey);
        _dot.Fill = Ui.Res(colorKey);
        _placeholder.Text = text;
        _loadingText.Text = text;
        bool playing = !string.IsNullOrEmpty(text) && text == Strings.T("live.status.playing");
        _placeholder.Visibility = string.IsNullOrEmpty(text) || playing
            ? Visibility.Collapsed
            : Visibility.Visible;
        // Content is rendered inside LibVLCSharp's ForegroundWindow, above the native video HWND.
        // VideoOverlay toggles through a sentinel so clearing actually reaches LibVLCSharp.
        if (playing || string.IsNullOrEmpty(text)) VideoOverlay.Hide(_videoView);
        else VideoOverlay.Show(_videoView, _loadingOverlay);
        StatusUpdated?.Invoke(this, text, colorKey);
    }

    /// <summary>Requested stream for the current view: polling policy overrides; fullscreen uses main; single view follows its option.</summary>
    private bool WantSubStream()
    {
        if (_pollUseMain is bool useMain)
        {
            bool hasMain = !string.IsNullOrWhiteSpace(Camera.MainUri);
            bool hasSub = !string.IsNullOrWhiteSpace(Camera.SubUri);
            if (useMain) return !hasMain && hasSub;
            return hasSub;
        }
        return LiveStreamPolicy.WantSubStream(
            Camera,
            AppState.Settings.PreferSubStream,
            AppState.Settings.AutoMainOnSingle,
            _highQualityView,
            _focusMode);
    }

    /// <summary>Polling stream policy: true = main stream, false = sub stream, null = normal live-view rules.</summary>
    public void SetPollingStream(bool? useMain)
    {
        if (_pollUseMain == useMain) return;
        _pollUseMain = useMain;
        ApplyStreamPreference();
    }

    public void SetHighQualityView(bool on)
    {
        if (_highQualityView == on) return;
        _highQualityView = on;
        ApplyStreamPreference();
    }

    public void Start()
    {
        if (_disposed) return;
        _wantLive = true;
        if (_videoView.Visibility != Visibility.Visible)
        {
            // Show the dark spinner overlay from the first frame, before VLC attaches.
            _videoView.Background = Ui.Res("VideoBgBrush");
            VideoOverlay.Show(_videoView, _loadingOverlay);
            _loadingText.Text = Strings.T("live.status.connecting");
            _videoView.Visibility = Visibility.Visible;
            if (!_pendingStart)
            {
                _pendingStart = true;
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _pendingStart = false;
                    if (_disposed || !_wantLive || _session.IsLive) return;
                    _session.Start(WantSubStream(), _volume);
                    ApplyButtonStates();
                }), DispatcherPriority.Background);
            }
            ApplyButtonStates();
            return;
        }
        _session.Start(WantSubStream(), _volume);
        ApplyButtonStates();
    }

    public void Reconnect()
    {
        if (_disposed) return;
        if (!_session.IsLive) return; // a paused tile must not start just because reconnect was clicked
        ResetZoom();
        _session.Reconnect();
        ApplyButtonStates();
    }

    /// <summary>Re-open the stream with the current main/sub preference (after the setting changed).</summary>
    public void ApplyStreamPreference()
    {
        if (_disposed || !_session.IsLive) return;
        bool wantSub = WantSubStream();
        if (_session.UseSub == wantSub) return;
        ResetZoom();
        _session.Start(wantSub, _volume);
        ApplyButtonStates();
    }

    public void Stop()
    {
        _wantLive = false;
        _zoom = 1f;
        UpdateZoomBadge();
        _session.Stop();
        VideoOverlay.Hide(_videoView);
        _videoView.Visibility = Visibility.Collapsed;
        ApplyButtonStates();
    }

    public void SetSelected(bool selected)
    {
        if (_selected == selected) return;
        _selected = selected;
        UpdateBorder();
    }

    /// <summary>Highlight this tile while a dragged tile is hovering over it.</summary>
    public void SetDropTarget(bool on)
    {
        if (_dropTarget == on) return;
        _dropTarget = on;
        UpdateBorder();
    }

    private void UpdateBorder()
    {
        BorderBrush = _dropTarget
            ? Ui.Res("DropTargetBrush")
            : _selected ? Ui.Res("AccentBrush") : Ui.Res("LineBrush");
    }

    private void UpdateName()
    {
        _nameText.Text = (Camera.Favorite ? "★ " : "") + Camera.Name + (Camera.ExcludeFromMosaic ? " · 隐" : "");
    }

    private void ApplyButtonStates()
    {
        _btnPlay.Content = _session.IsLive ? Strings.T("live.btn.stop") : Strings.T("live.btn.play");
        _btnPlay.Style = Ui.Style(_session.IsLive ? "TileButtonOn" : "TileButton");
        _btnStream.Content = _session.IsLive && _session.UseSub ? "辅" : "主";
        _btnStream.Style = Ui.Style(_session.IsLive && _session.UseSub ? "TileButtonOn" : "TileButton");

        _btnHide.Content = Strings.T(Camera.ExcludeFromMosaic ? "live.menu.show" : "live.menu.hide");
        _btnHide.Style = Ui.Style(Camera.ExcludeFromMosaic ? "TileButtonOn" : "TileButton");
        _btnFav.Content = Strings.T(Camera.Favorite ? "live.menu.favRemove" : "live.menu.favAdd");
        _btnFav.Style = Ui.Style(Camera.Favorite ? "TileButtonOn" : "TileButton");
        UpdateName();
    }

    /// <summary>Show why this tile is idle (e.g. live-stream limit reached) without starting it.</summary>
    public void ShowIdleHint(string text)
    {
        if (_disposed || _session.IsLive) return;
        _statusText.Text = Strings.T("live.status.paused");
        _statusText.Foreground = Ui.Res("MutedBrush");
        _dot.Fill = Ui.Res("MutedBrush");
        _placeholder.Text = text;
        _placeholder.Visibility = Visibility.Visible;
        VideoOverlay.Hide(_videoView);
    }

    /// <summary>Single-camera immersive mode: the tile fills the page and “全” toggles to “退”.</summary>
    public void SetFocusMode(bool on)
    {
        if (_focusMode == on) return;
        _focusMode = on;
        _btnFull.Content = on ? "退" : "全";
        _btnFull.ToolTip = Strings.T(on ? "live.tip.exitFullscreen" : "live.tip.fullscreen");
        _btnFull.Style = Ui.Style(on ? "TileButtonOn" : "TileButton");
        Margin = on ? new Thickness(0) : new Thickness(4);
        // Entering fullscreen switches this one remaining stream to main; leaving it returns to
        // the normal mosaic/single-view preference. No-op when the tile is not live yet (Start()
        // will pick the right stream), so it never causes a duplicate connection.
        ApplyStreamPreference();
    }

    public void SetDragEnabled(bool on)
    {
        _dragEnabled = on;
        if (!on) CancelDragArm();
    }

    public void SetZoomEnabled(bool on)
    {
        _zoomEnabled = on;
        if (!on) ResetZoom();
    }

    private void OnPlayPauseClick()
    {
        if (_session.IsLive) Stop(); else Start();
        ApplyButtonStates();
    }

    private void OnStreamClick()
    {
        if (!_session.IsLive) return;
        ResetZoom();
        _session.SwitchStream();
        ApplyButtonStates();
    }

    private void OnReconnectClick()
    {
        if (_session.IsLive)
        {
            ResetZoom();
            _session.Reconnect();
            ApplyButtonStates();
        }
    }

    private bool TryHandleWheel(MouseWheelEventArgs e)
    {
        if (!_zoomEnabled || !_session.IsLive) return false;
        float factor = e.Delta > 0 ? 1.25f : 0.8f;
        float next = Math.Clamp(_zoom * factor, 1f, 8f);
        if (Math.Abs(next - _zoom) < 0.01f) return true;
        _zoom = next;
        _session.Zoom = _zoom;
        UpdateZoomBadge();
        return true;
    }

    private void UpdateZoomBadge()
    {
        bool on = _zoom > 1.01f;
        _zoomText.Text = on ? $"{_zoom:0.#}×" : "";
        _zoomText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ResetZoom()
    {
        if (_zoom > 1.01f)
        {
            _zoom = 1f;
            try { _session.Zoom = 1f; } catch { }
        }
        UpdateZoomBadge();
    }

    private void HandleDoubleClick()
    {
        if (_zoom > 1.01f)
        {
            ResetZoom();
            return;
        }
        FullscreenRequested?.Invoke(this);
    }

    private void ToggleMorePopup()
    {
        if (_morePopup != null && _morePopup.IsOpen)
        {
            _morePopup.IsOpen = false;
            return;
        }
        if (_morePopup == null)
        {
            var stack = new StackPanel { Width = 142 };
            foreach (var b in new[] { _btnFloat, _btnHide, _btnReconnect, _btnFav })
            {
                b.HorizontalAlignment = HorizontalAlignment.Stretch;
                b.Margin = new Thickness(0, 0, 0, 5);
                b.Padding = new Thickness(10, 6, 10, 6);
                b.FontSize = 12;
                stack.Children.Add(b);
            }
            var border = new Border
            {
                Background = Ui.Res("PanelBrush"),
                BorderBrush = Ui.Res("LineBrush"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                Child = stack
            };
            _morePopup = new Popup
            {
                PlacementTarget = _btnMore,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                VerticalOffset = 4,
                Child = border
            };
        }
        _morePopup.IsOpen = true;
    }

    private void CloseMorePopup()
    {
        if (_morePopup != null) _morePopup.IsOpen = false;
    }

    private void OnHideClick(object sender, RoutedEventArgs e)
    {
        CloseMorePopup();
        Camera.ExcludeFromMosaic = !Camera.ExcludeFromMosaic;
        try { AppState.Save(); } catch { }
        ApplyButtonStates();
        LayoutChanged?.Invoke();
        if (Camera.ExcludeFromMosaic)
            AppState.Toast(Strings.T("live.hidden.toast", Camera.Name));
    }

    private void OnFavoriteClick(object sender, RoutedEventArgs e)
    {
        CloseMorePopup();
        Camera.Favorite = !Camera.Favorite;
        try { AppState.Save(); } catch { }
        ApplyButtonStates();
        FavoriteChanged?.Invoke();
        AppState.Toast(Strings.T(Camera.Favorite ? "live.fav.added" : "live.fav.removed", Camera.Name));
    }

    public void Snapshot()
    {
        if (_session.Player == null)
        {
            AppState.Toast(Strings.T("live.snapshot.fail"));
            return;
        }
        try
        {
            var dir = AppState.SnapshotFolder;
            Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"{PathUtil.SafeName(Camera.Name, 30)}_{DateTime.Now:yyyyMMdd_HHmmss}.jpg");
            if (!_session.TakeSnapshot(file))
            {
                AppState.Toast(Strings.T("live.snapshot.fail"));
                return;
            }
            AppState.Toast(Strings.T("live.snapshot.ok", file));
        }
        catch (Exception ex)
        {
            AppState.Toast(Strings.T("live.snapshot.fail") + ": " + ex.Message);
        }
    }

    private void OpenFloating()
    {
        var w = new FloatingCameraWindow(_ref, _session.IsLive && _session.UseSub, _volume);
        w.Show();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wantLive = false;
        CancelDragArm();
        CloseMorePopup();
        _session.Dispose();
    }
}
