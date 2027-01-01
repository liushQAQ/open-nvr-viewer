using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using OpenNvrViewer.Core;
using OpenNvrViewer.Services;
using OpenNvrViewer.Views;

namespace OpenNvrViewer;

public interface IPage
{
    void OnShown();
    void OnHidden() { }
}

public sealed class MainWindow : Window
{
    private const int HotkeyId = 0x4F4E;
    private const int WmHotkey = 0x0312;
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint VkK = 0x4B;
    private const string HotkeyText = "Ctrl + Alt + K";

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly LivePage _live;
    private readonly PlaybackPage _playback;
    private readonly DevicesPage _devices;
    private readonly SettingsPage _settings;
    private readonly FrameworkElement[] _pages;
    private readonly TextBlock _titleText;
    private readonly TextBlock _statusText;
    private readonly Button _btnTopmost;
    private readonly Grid _rootGrid;
    private readonly Grid _mainGrid;
    private readonly Border _sidebar;
    private readonly Border _header;
    private readonly Border _statusBar;
    private readonly List<Button> _navButtons = new();
    private readonly DispatcherTimer _toastTimer;
    private System.Windows.Forms.NotifyIcon? _tray;
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _exiting;
    private bool _trayBalloonShown;
    private bool _suspended;
    private bool _liveFocusActive;
    private bool _dutyActive;
    private WindowState _preFocusState = WindowState.Normal;
    private WindowState _preDutyState = WindowState.Normal;

    public MainWindow(SettingsStore store)
    {
        Title = Strings.T("app.title") + " · OpenNvrViewer";
        MinWidth = 1120;
        MinHeight = 720;
        // Default size must fit inside the working area of high-DPI screens (e.g. 1920x1080 @125%
        // leaves only 1536x832 DIP); otherwise centering pushes the title bar and the window
        // buttons off-screen and the bottom/right edges can no longer be grabbed for resizing.
        var wa = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(1400, wa.Width - 24));
        Height = Math.Max(MinHeight, Math.Min(880, wa.Height - 24));
        MinWidth = Math.Min(MinWidth, wa.Width);
        MinHeight = Math.Min(MinHeight, wa.Height);
        Background = Ui.Res("BgBrush");
        FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.CanResize;
        Topmost = AppState.Settings.AlwaysOnTop;

        _rootGrid = new Grid();
        var root = _rootGrid;
        _rootGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        _rootGrid.ColumnDefinitions.Add(new ColumnDefinition());

        // ---------------- sidebar ----------------
        _sidebar = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0)
        };
        var sidebar = _sidebar;
        var side = new DockPanel { Margin = new Thickness(12, 18, 12, 12) };

        var brand = new StackPanel { Margin = new Thickness(4, 0, 0, 20) };
        brand.Children.Add(Ui.Txt("OpenNVR", 24, "AccentBrush", true));
        var sub = Ui.Txt(Strings.T("app.title"), 11, "MutedBrush");
        sub.Margin = new Thickness(1, 2, 0, 0);
        brand.Children.Add(sub);
        DockPanel.SetDock(brand, Dock.Top);
        side.Children.Add(brand);

        var appVersion = typeof(MainWindow).Assembly.GetName().Version;
        var versionText = appVersion == null ? "?" : $"{appVersion.Major}.{appVersion.Minor}.{appVersion.Build}";
        var footer = Ui.Txt($"v{versionText} · MIT · liushQAQ", 11, "MutedBrush");
        footer.Margin = new Thickness(4, 0, 0, 0);
        DockPanel.SetDock(footer, Dock.Bottom);
        side.Children.Add(footer);

        var nav = new StackPanel();
        string[] navKeys = { "nav.live", "nav.playback", "nav.devices", "nav.settings" };
        for (int i = 0; i < navKeys.Length; i++)
        {
            int idx = i;
            var b = new Button
            {
                Content = Strings.T(navKeys[i]),
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 4),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 14,
                Cursor = Cursors.Hand
            };
            b.Click += (_, _) => SelectPage(idx);
            nav.Children.Add(b);
            _navButtons.Add(b);
        }
        side.Children.Add(nav);
        sidebar.Child = side;
        Grid.SetColumn(sidebar, 0);
        root.Children.Add(sidebar);

        // ---------------- main area ----------------
        _mainGrid = new Grid();
        var main = _mainGrid;
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) });
        main.RowDefinitions.Add(new RowDefinition());
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });

        _header = new Border
        {
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(18, 0, 12, 0)
        };
        var header = _header;
        var headerDock = new DockPanel { LastChildFill = false };
        _titleText = Ui.Txt(Strings.T("nav.live"), 18, "TextBrush", true);
        DockPanel.SetDock(_titleText, Dock.Left);

        var rightBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _btnTopmost = Ui.Btn(Strings.T("main.topmost"), null, Strings.T("main.topmost"));
        _btnTopmost.Click += (_, _) => ToggleTopmost();
        var btnTray = Ui.Btn(Strings.T("main.tray"), null, Strings.T("main.toTray"));
        btnTray.Click += (_, _) => HideToTray();
        btnTray.Margin = new Thickness(6, 0, 0, 0);

        // Window minimize/maximize/close are provided by the native title bar; do not duplicate
        // them in the in-app header (they overlapped and were easy to confuse).
        rightBar.Children.Add(_btnTopmost);
        rightBar.Children.Add(btnTray);
        DockPanel.SetDock(rightBar, Dock.Right);

        headerDock.Children.Add(rightBar);
        headerDock.Children.Add(_titleText);
        header.Child = headerDock;
        Grid.SetRow(header, 0);
        main.Children.Add(header);

        var content = new Grid();
        _live = new LivePage();
        _playback = new PlaybackPage();
        _devices = new DevicesPage();
        _settings = new SettingsPage();
        _pages = new FrameworkElement[] { _live, _playback, _devices, _settings };
        foreach (var p in _pages)
        {
            p.Visibility = Visibility.Collapsed;
            content.Children.Add(p);
        }
        Grid.SetRow(content, 1);
        main.Children.Add(content);

        _statusBar = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("LineBrush"),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(14, 0, 14, 0)
        };
        var statusBar = _statusBar;
        _statusText = Ui.Txt(Strings.T("main.status.ready"), 12, "MutedBrush");
        statusBar.Child = _statusText;
        Grid.SetRow(statusBar, 2);
        main.Children.Add(statusBar);

        Grid.SetColumn(main, 1);
        root.Children.Add(main);
        Content = root;

        AppState.Main = this;
        AppState.ToastRequested += OnToast;

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            _statusText.Text = Strings.T("main.status.ready");
        };

        SetupTray();
        SourceInitialized += OnSourceInitialized;
        Closing += OnClosing;
        Closed += (_, _) => Cleanup();
        // Window minimized or hidden to tray: stop live streams so no bandwidth/memory is spent
        // while nobody is looking; resume automatically when the window comes back.
        StateChanged += (_, _) =>
        {
            UpdateSuspension();
        };
        Loaded += (_, _) =>
        {
            EnsureOnScreen();
            ScheduleStartupUpdateCheck();
        };
        IsVisibleChanged += (_, _) => UpdateSuspension();

        ApplyTopmostFromSettings();
        SystemIntegration.ApplyAutostart(AppState.Settings.StartWithWindows);
        SelectPage(0);
    }

    private int _currentPage = -1;
    private bool _updateDialogOpen;

    // ---------------- automatic update check ----------------
    private void ScheduleStartupUpdateCheck()
    {
        if (!AppState.Settings.AutoCheckUpdate) return;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            await RunStartupUpdateCheckAsync();
        };
        timer.Start();
    }

    private async Task RunStartupUpdateCheckAsync()
    {
        try
        {
            await AppUpdater.Instance.CheckAsync();
            var up = AppUpdater.Instance;
            if (!up.HasUpdate) return;

            if (IsVisible && WindowState != WindowState.Minimized)
            {
                if (_updateDialogOpen) return;
                _updateDialogOpen = true;
                var dlg = new UpdateDialog(this);
                dlg.Closed += (_, _) => _updateDialogOpen = false;
                dlg.Show();
            }
            else if (AppState.Settings.AutoDownloadUpdate)
            {
                // Hidden in tray at startup: download silently and notify when ready.
                await up.EnsureDownloadedAsync();
                if (!IsVisible && _tray != null && up.Latest != null)
                {
                    try
                    {
                        _tray.ShowBalloonTip(2500, "OpenNVR Viewer",
                            Strings.T("set.ready", up.Latest.Version),
                            System.Windows.Forms.ToolTipIcon.Info);
                    }
                    catch { }
                }
            }
        }
        catch
        {
            // Startup update check must never interrupt normal use; status stays visible in Settings.
        }
    }

    /// <summary>Exit without the tray-close interception so the update helper can replace files.</summary>
    public void CloseForUpdate()
    {
        _exiting = true;
        Close();
    }

    // ---------------- live playback suspension (minimized / tray) ----------------
    private void UpdateSuspension()
    {
        var hidden = !IsVisible || WindowState == WindowState.Minimized;
        if (hidden == _suspended) return;
        _suspended = hidden;
        if (_currentPage < 0 || _currentPage >= _pages.Length) return;
        if (_pages[_currentPage] is not IPage pg) return;
        if (hidden) pg.OnHidden();
        else pg.OnShown();
    }

    // ---------------- navigation ----------------
    private void SelectPage(int index)
    {
        if (index < 0 || index >= _pages.Length) return;
        if (_currentPage >= 0 && _currentPage != index && _pages[_currentPage] is IPage prev) prev.OnHidden();
        _currentPage = index;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;

        string[] navKeys = { "nav.live", "nav.playback", "nav.devices", "nav.settings" };
        _titleText.Text = Strings.T(navKeys[index]);

        for (int i = 0; i < _navButtons.Count; i++)
        {
            var on = i == index;
            _navButtons[i].Background = on ? Ui.Res("Panel2Brush") : Brushes.Transparent;
            _navButtons[i].Foreground = on ? Ui.Res("AccentBrush") : Ui.Res("TextBrush");
            _navButtons[i].FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
        }

        if (_pages[index] is IPage pg && !_suspended) pg.OnShown();
    }

    // ---------------- single-camera immersive live mode ----------------
    /// <summary>
    /// Hide app chrome while one live tile fills the window (entered from a tile's “全” button).
    /// Other tiles are stopped and the focused tile switches to its main stream, leaving only
    /// one connection alive for the clearest single-camera picture.
    /// </summary>
    public void SetLiveFocus(bool on)
    {
        if (_liveFocusActive == on) return;
        _liveFocusActive = on;
        if (on)
        {
            _preFocusState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _sidebar.Visibility = Visibility.Collapsed;
            _header.Visibility = Visibility.Collapsed;
            _statusBar.Visibility = Visibility.Collapsed;
            _rootGrid.ColumnDefinitions[0].Width = new GridLength(0);
            _mainGrid.RowDefinitions[0].Height = new GridLength(0);
            _mainGrid.RowDefinitions[2].Height = new GridLength(0);
            if (WindowState != WindowState.Maximized) WindowState = WindowState.Maximized;
        }
        else
        {
            _sidebar.Visibility = Visibility.Visible;
            _header.Visibility = Visibility.Visible;
            _statusBar.Visibility = Visibility.Visible;
            _rootGrid.ColumnDefinitions[0].Width = new GridLength(190);
            _mainGrid.RowDefinitions[0].Height = new GridLength(54);
            _mainGrid.RowDefinitions[2].Height = new GridLength(30);
            if (_preFocusState != WindowState.Maximized) WindowState = _preFocusState;
        }
    }

    /// <summary>
    /// Clean wall-mode chrome: hide sidebar/header/status bar and maximize, while leaving the
    /// existing live tiles and their streams untouched (no reconnect, no extra bandwidth).
    /// </summary>
    public void SetDutyMode(bool on)
    {
        if (_dutyActive == on) return;
        _dutyActive = on;
        if (on)
        {
            _preDutyState = WindowState == WindowState.Minimized ? WindowState.Normal : WindowState;
            _sidebar.Visibility = Visibility.Collapsed;
            _header.Visibility = Visibility.Collapsed;
            _statusBar.Visibility = Visibility.Collapsed;
            _rootGrid.ColumnDefinitions[0].Width = new GridLength(0);
            _mainGrid.RowDefinitions[0].Height = new GridLength(0);
            _mainGrid.RowDefinitions[2].Height = new GridLength(0);
            if (WindowState != WindowState.Maximized) WindowState = WindowState.Maximized;
        }
        else
        {
            _sidebar.Visibility = Visibility.Visible;
            _header.Visibility = Visibility.Visible;
            _statusBar.Visibility = Visibility.Visible;
            _rootGrid.ColumnDefinitions[0].Width = new GridLength(190);
            _mainGrid.RowDefinitions[0].Height = new GridLength(54);
            _mainGrid.RowDefinitions[2].Height = new GridLength(30);
            if (_preDutyState != WindowState.Maximized) WindowState = _preDutyState;
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _live.IsFocusMode)
        {
            _live.ExitFocus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && _live.IsDutyMode)
        {
            _live.ExitDutyMode();
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

    // ---------------- window placement ----------------
    /// <summary>Keep the window inside the current screen work area (fixes title bar / edges going off-screen).</summary>
    private void EnsureOnScreen()
    {
        if (WindowState != WindowState.Normal) return;
        var wa = SystemParameters.WorkArea;
        if (Width > wa.Width) Width = wa.Width;
        if (Height > wa.Height) Height = wa.Height;
        if (Left < wa.Left) Left = wa.Left;
        if (Top < wa.Top) Top = wa.Top;
        if (Left + Width > wa.Right) Left = Math.Max(wa.Left, wa.Right - Width);
        if (Top + Height > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
    }

    // ---------------- topmost ----------------
    public void ApplyTopmostFromSettings()
    {
        var on = AppState.Settings.AlwaysOnTop;
        Topmost = on;
        _btnTopmost.Style = on
            ? (Style)Application.Current.FindResource("AccentButton")
            : (Style)Application.Current.FindResource(typeof(Button));
    }

    private void ToggleTopmost()
    {
        AppState.Settings.AlwaysOnTop = !AppState.Settings.AlwaysOnTop;
        try { AppState.Save(); } catch { }
        ApplyTopmostFromSettings();
        if (_settings.IsVisible)
        {
            // keep checkbox in sync when settings page is rebuilt next time
        }
    }

    // ---------------- toast ----------------
    private void OnToast(string msg)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => OnToast(msg)));
            return;
        }
        _statusText.Text = msg;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    // ---------------- tray ----------------
    private void SetupTray()
    {
        _tray = new System.Windows.Forms.NotifyIcon();
        try
        {
            _tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!)
                         ?? System.Drawing.SystemIcons.Application;
        }
        catch
        {
            _tray.Icon = System.Drawing.SystemIcons.Application;
        }
        _tray.Text = "OpenNVR Viewer";
        _tray.Visible = true;

        var menu = new System.Windows.Forms.ContextMenuStrip();
        var miShow = new System.Windows.Forms.ToolStripMenuItem(Strings.T("tray.show"));
        miShow.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        var miExit = new System.Windows.Forms.ToolStripMenuItem(Strings.T("tray.exit"));
        miExit.Click += (_, _) => Dispatcher.BeginInvoke(new Action(ExitApp));
        menu.Items.Add(miShow);
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add(miExit);
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
    }

    public void HideToTray()
    {
        Hide();
        if (!_trayBalloonShown && _tray != null)
        {
            _trayBalloonShown = true;
            try { _tray.ShowBalloonTip(2000, "OpenNVR Viewer", Strings.T("tray.minimized"), System.Windows.Forms.ToolTipIcon.Info); }
            catch { }
        }
    }

    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (AppState.Settings.AlwaysOnTop) Topmost = true;
        Focus();
    }

    private void ExitApp()
    {
        _exiting = true;
        Close();
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!_exiting && AppState.Settings.MinimizeToTray && _tray != null)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
    }

    private void Cleanup()
    {
        try { if (_hwnd != IntPtr.Zero) UnregisterHotKey(_hwnd, HotkeyId); } catch { }
        try { _hwndSource?.RemoveHook(WndProc); } catch { }
        try
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
        }
        catch { }
    }

    // ---------------- global hotkey ----------------
    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        try { RegisterHotKey(_hwnd, HotkeyId, ModControl | ModAlt, VkK); } catch { }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            Dispatcher.BeginInvoke(new Action(ShowFromTray));
            handled = true;
        }
        return IntPtr.Zero;
    }
}
