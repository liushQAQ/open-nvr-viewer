using System.Runtime.InteropServices;
using System.Windows.Threading;
using LibVLCSharp.WPF;

namespace OpenNvrViewer;

/// <summary>
/// Paints LibVLCSharp's native HwndHost child window black instead of the Win32 STATIC
/// control default light grey. The foreground overlay normally hides this surface, but DWM
/// composition can expose one frame of the native window while a player is being attached or
/// detached; black is invisible on the dark UI and can never flash white.
/// </summary>
internal static class VideoSurface
{
    private const int GWLP_WNDPROC = -4;
    private const uint WM_ERASEBKGND = 0x0014;

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
    private static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern int FillRect(IntPtr hDC, ref RECT rect, IntPtr hbr);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateSolidBrush(uint color);

    private sealed class Hook
    {
        public WndProcDelegate Proc = null!;
        public IntPtr OldProc;
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<IntPtr, Hook> Hooks = new();
    private static readonly IntPtr BlackBrush = CreateSolidBrush(0);
    private static readonly HashSet<VideoView> Watched = new();

    public static void Ensure(VideoView view)
    {
        lock (Gate)
        {
            if (!Watched.Add(view)) return;
        }
        view.Loaded += OnLoaded;
        if (view.IsLoaded) Install(view);
    }

    private static void OnLoaded(object sender, System.Windows.RoutedEventArgs e)
    {
        var view = (VideoView)sender;
        Install(view);
        view.Dispatcher.BeginInvoke(new Action(() => Install(view)), DispatcherPriority.Background);
    }

    private static void Install(VideoView view)
    {
        try
        {
            view.ApplyTemplate();
            if (view.Template?.FindName("PART_PlayerHost", view) is not System.Windows.Interop.HwndHost host) return;
            var hwnd = host.Handle;
            if (hwnd == IntPtr.Zero) return;
            lock (Gate)
            {
                if (Hooks.ContainsKey(hwnd)) return;
                var hook = new Hook();
                hook.Proc = (h, msg, wParam, lParam) =>
                {
                    if (msg == WM_ERASEBKGND)
                    {
                        if (GetClientRect(h, out var rc))
                            FillRect(wParam, ref rc, BlackBrush);
                        return new IntPtr(1);
                    }
                    return CallWindowProc(hook.OldProc, h, msg, wParam, lParam);
                };
                hook.OldProc = SetWindowLongPtr(hwnd, GWLP_WNDPROC, Marshal.GetFunctionPointerForDelegate(hook.Proc));
                if (hook.OldProc == IntPtr.Zero) return;
                Hooks[hwnd] = hook;
            }
        }
        catch
        {
            // Cosmetic only: playback must still work with the stock native host.
        }
    }
}
