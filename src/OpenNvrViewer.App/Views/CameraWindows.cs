using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LibVLCSharp.WPF;
using OpenNvrViewer.Core;
using OpenNvrViewer.Services;

namespace OpenNvrViewer.Views;

/// <summary>Small always-on-top window mirroring one camera (independent connection).</summary>
public sealed class FloatingCameraWindow : Window
{
    private readonly CameraRef _ref;
    private readonly bool _sub;
    private readonly int _volume;
    private readonly VideoView _view = new();
    private readonly LiveSession _session;
    private readonly TextBlock _status;
    private readonly Grid _loadingOverlay;
    private readonly TextBlock _loadingText;
    private bool _disposed;

    public FloatingCameraWindow(CameraRef cr, bool sub, int volume)
    {
        _ref = cr;
        _sub = sub;
        _volume = volume;

        Title = cr.Camera.Name + " · OpenNVR";
        Width = 520;
        Height = 340;
        MinWidth = 320;
        MinHeight = 220;
        Topmost = true;
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        Owner = AppState.Main;
        WindowStartupLocation = WindowStartupLocation.Manual;
        if (AppState.Main != null)
        {
            Left = AppState.Main.Left + 100;
            Top = AppState.Main.Top + 100;
        }

        _session = new LiveSession(cr, _view);
        _session.StatusChanged += OnStatus;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var host = new Grid { Background = Ui.Res("VideoBgBrush") };
        _loadingText = new TextBlock
        {
            Text = Strings.T("live.status.connecting"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0)
        };
        _loadingOverlay = VideoOverlay.Veil(34, _loadingText);
        _view.Background = Ui.Res("VideoBgBrush");
        VideoOverlay.Show(_view, _loadingOverlay);
        host.Children.Add(_view);
        Grid.SetRow(host, 0);
        root.Children.Add(host);

        var bar = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(8, 4, 8, 4)
        };
        var dock = new DockPanel { LastChildFill = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        var btnSnap = Ui.Btn("抓拍", null, Strings.T("live.tip.snapshot"));
        btnSnap.Click += (_, _) => Snapshot();
        var btnReconnect = Ui.Btn("重连", null, Strings.T("live.tip.reconnect"));
        btnReconnect.Click += (_, _) => _session.Reconnect();
        buttons.Children.Add(btnSnap);
        buttons.Children.Add(btnReconnect);
        DockPanel.SetDock(buttons, Dock.Right);
        _status = Ui.Txt(Strings.T("live.status.connecting"), 12, "MutedBrush");
        dock.Children.Add(buttons);
        dock.Children.Add(_status);
        bar.Child = dock;
        Grid.SetRow(bar, 1);
        root.Children.Add(bar);

        Content = root;

        Loaded += (_, _) => _session.Start(_sub, _volume);
        Closed += (_, _) => DisposeSession();
    }

    private void OnStatus(string text, string colorKey)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnStatus(text, colorKey)));
            return;
        }
        _status.Text = text;
        _status.Foreground = Ui.Res(colorKey);
        _loadingText.Text = text;
        bool playing = text == Strings.T("live.status.playing");
        if (playing || string.IsNullOrEmpty(text)) VideoOverlay.Hide(_view);
        else VideoOverlay.Show(_view, _loadingOverlay);
    }

    private void Snapshot()
    {
        try
        {
            var dir = AppState.SnapshotFolder;
            System.IO.Directory.CreateDirectory(dir);
            var file = System.IO.Path.Combine(dir, $"{PathUtil.SafeName(_ref.Camera.Name, 30)}_{DateTime.Now:yyyyMMdd_HHmmss}.jpg");
            if (_session.TakeSnapshot(file)) AppState.Toast(Strings.T("live.snapshot.ok", file));
            else AppState.Toast(Strings.T("live.snapshot.fail"));
        }
        catch (Exception ex)
        {
            AppState.Toast(Strings.T("live.snapshot.fail") + ": " + ex.Message);
        }
    }

    private void DisposeSession()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeSession();
        base.OnClosed(e);
    }
}

/// <summary>Borderless fullscreen view with a slim top bar (so exit is always clickable above the video surface).</summary>
public sealed class FullscreenWindow : Window
{
    private readonly CameraRef _ref;
    private readonly bool _sub;
    private readonly int _volume;
    private readonly VideoView _view = new();
    private readonly LiveSession _session;
    private readonly TextBlock _status;
    private readonly Grid _loadingOverlay;
    private readonly TextBlock _loadingText;
    private bool _disposed;

    public FullscreenWindow(CameraRef cr, bool sub, int volume)
    {
        _ref = cr;
        _sub = sub;
        _volume = volume;

        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowState = WindowState.Maximized;
        Topmost = true;
        Background = Brushes.Black;
        Title = cr.Camera.Name + " · OpenNVR";
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");

        _session = new LiveSession(cr, _view);
        _session.StatusChanged += OnStatus;

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        root.RowDefinitions.Add(new RowDefinition());

        var bar = new Border
        {
            Background = Ui.Hex("#181D26"),
            Padding = new Thickness(12, 0, 8, 0)
        };
        var dock = new DockPanel { LastChildFill = true };
        var btnExit = Ui.Btn(Strings.T("common.close") + " (Esc)");
        btnExit.Click += (_, _) => Close();
        DockPanel.SetDock(btnExit, Dock.Right);
        _status = Ui.Txt(Strings.T("live.status.connecting"), 12, "MutedBrush");
        _status.Margin = new Thickness(8, 0, 0, 0);
        var name = Ui.Txt(cr.Camera.Name, 14, "TextBrush", true);
        dock.Children.Add(btnExit);
        dock.Children.Add(_status);
        dock.Children.Add(name);
        bar.Child = dock;
        Grid.SetRow(bar, 0);
        root.Children.Add(bar);

        var host = new Grid { Background = Brushes.Black };
        _loadingText = new TextBlock
        {
            Text = Strings.T("live.status.connecting"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        };
        _loadingOverlay = VideoOverlay.Veil(38, _loadingText);
        _view.Background = Ui.Res("VideoBgBrush");
        VideoOverlay.Show(_view, _loadingOverlay);
        host.Children.Add(_view);
        Grid.SetRow(host, 1);
        root.Children.Add(host);

        Content = root;

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
        Loaded += (_, _) =>
        {
            _session.Start(_sub, _volume);
            Activate();
            Focus();
        };
        Closed += (_, _) => DisposeSession();
    }

    private void OnStatus(string text, string colorKey)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnStatus(text, colorKey)));
            return;
        }
        _status.Text = text;
        _status.Foreground = Ui.Res(colorKey);
        _loadingText.Text = text;
        bool playing = text == Strings.T("live.status.playing");
        if (playing || string.IsNullOrEmpty(text)) VideoOverlay.Hide(_view);
        else VideoOverlay.Show(_view, _loadingOverlay);
    }

    private void DisposeSession()
    {
        if (_disposed) return;
        _disposed = true;
        _session.Dispose();
    }

    protected override void OnClosed(EventArgs e)
    {
        DisposeSession();
        base.OnClosed(e);
    }
}
