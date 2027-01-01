using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace OpenNvrViewer.Views;

/// <summary>
/// Lightweight click-through floating card shown while a live camera tile is dragged.
/// It is a normal opaque WPF window (no layered transparency, no effects, no screen capture)
/// and simply follows the cursor so the dragged camera visibly floats without adding load.
/// </summary>
internal sealed class TileDragGhost : Window
{
    private const int GwlExStyle = -20;
    private const long WsExTransparent = 0x00000020L;
    private const long WsExToolWindow = 0x00000080L;
    private const long WsExNoActivate = 0x08000000L;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    private const double CardWidth = 300;
    private const double CardHeight = 76;
    private const double CursorOffset = 16;

    private readonly Window _ownerWindow;
    private DispatcherTimer? _timer;

    private TileDragGhost(Window owner, string title)
    {
        _ownerWindow = owner;

        var grip = new TextBlock
        {
            Text = "⋮⋮",
            Foreground = Ui.Res("AccentBrush"),
            FontSize = 12,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var name = new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(title) ? "OpenNVR" : title,
            Foreground = Ui.Res("TextBrush"),
            FontWeight = FontWeights.SemiBold,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        var titleRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(grip, Dock.Left);
        titleRow.Children.Add(grip);
        titleRow.Children.Add(name);

        var hint = new TextBlock
        {
            Text = Strings.T("live.tip.drag"),
            Foreground = Ui.Res("MutedBrush"),
            FontSize = 10,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 3, 0, 0)
        };

        var stack = new StackPanel();
        stack.Children.Add(titleRow);
        stack.Children.Add(hint);

        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = false;
        Background = Ui.Res("PanelBrush");
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = false;
        Focusable = false;
        IsHitTestVisible = false;
        Width = CardWidth;
        Height = CardHeight;
        Content = new Border
        {
            Background = Ui.Res("PanelBrush"),
            BorderBrush = Ui.Res("AccentBrush"),
            BorderThickness = new Thickness(2),
            Padding = new Thickness(10, 6, 10, 6),
            Child = stack
        };
    }

    public static TileDragGhost? ShowFor(Window? owner, string title)
    {
        if (owner == null) return null;
        var ghost = new TileDragGhost(owner, title);
        try
        {
            ghost.Show();
            ghost.UpdatePosition();
            ghost._timer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            ghost._timer.Tick += (_, _) => ghost.UpdatePosition();
            ghost._timer.Start();
            return ghost;
        }
        catch
        {
            ghost.EndTracking();
            try { ghost.Close(); } catch { }
            return null;
        }
    }

    public void EndTracking()
    {
        if (_timer == null) return;
        _timer.Stop();
        _timer = null;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
        style |= WsExTransparent | WsExToolWindow | WsExNoActivate;
        SetWindowLongPtr(hwnd, GwlExStyle, new IntPtr(style));
        try
        {
            int preference = DwmwcpRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));
        }
        catch { }
    }

    private void UpdatePosition()
    {
        if (!IsVisible || !GetCursorPos(out CursorPoint point)) return;

        double x = point.X;
        double y = point.Y;
        var source = PresentationSource.FromVisual(_ownerWindow);
        if (source?.CompositionTarget != null)
        {
            Point dip = source.CompositionTarget.TransformFromDevice.Transform(new Point(point.X, point.Y));
            x = dip.X;
            y = dip.Y;
        }

        double left = x + CursorOffset;
        double top = y + CursorOffset;
        Rect workArea = SystemParameters.WorkArea;
        if (left + Width > workArea.Right) left = x - Width - CursorOffset;
        if (top + Height > workArea.Bottom) top = y - Height - CursorOffset;
        if (left < workArea.Left) left = workArea.Left;
        if (top < workArea.Top) top = workArea.Top;
        Left = left;
        Top = top;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorPoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
