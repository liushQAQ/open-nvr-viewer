using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using LibVLCSharp.WPF;

namespace OpenNvrViewer;

/// <summary>
/// Helpers for showing a loading veil on top of LibVLCSharp's WPF VideoView.
///
/// LibVLCSharp moves the assigned Content into its transparent ForegroundWindow and
/// immediately resets VideoView.Content back to null. Assigning null afterwards is a
/// no-op (old value is already null), so the old overlay would stay on screen forever
/// even while the video is playing. Always toggle through a distinct sentinel object
/// so every Show/Hide call changes the property value and reaches OnContentChanged.
/// </summary>
public static class VideoOverlay
{
    // A fresh collapsed, empty Grid is a safe "nothing to show" payload: some
    // ContentControl hosts stringify non-UI objects, which would leave a stray
    // "System.Object" label behind, while a collapsed Grid renders nothing.
    // Each VideoView needs its own instance because a WPF Visual can only have
    // one parent (sharing one sentinel across tiles throws "already a child").
    public static void Hide(VideoView view)
    {
        view.Content = new Grid
        {
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
    }

    /// <summary>Opaque dark loading panel that fills the whole video area.</summary>
    public static Grid Veil(double spinnerSize, TextBlock text)
    {
        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        stack.Children.Add(Ui.Spinner(spinnerSize));
        stack.Children.Add(text);
        var veil = new Grid
        {
            Background = Ui.Res("VideoBgBrush"),
            IsHitTestVisible = false
        };
        veil.Children.Add(stack);
        return veil;
    }

    public static void Show(VideoView view, UIElement overlay)
    {
        VideoSurface.Ensure(view);
        view.Content = overlay;
    }

    /// <summary>
    /// LibVLCSharp only hides its top-level ForegroundWindow on HwndHost.Unloaded, not when the
    /// VideoView is merely collapsed. A page that keeps its VideoView alive while navigating away
    /// would leave an invisible/transparent owned window covering other pages and swallowing clicks.
    /// </summary>
    public static void HideForeground(VideoView view)
    {
        var window = GetForeground(view);
        if (window == null) return;
        try { window.Hide(); } catch { }
    }

    /// <summary>Re-show LibVLCSharp's overlay window after HideForeground and re-align it in one pass.</summary>
    public static void ShowForeground(VideoView view)
    {
        var window = GetForeground(view);
        if (window == null) return;
        try
        {
            if (!window.IsVisible) window.Show();
            window.GetType()
                .GetMethod("AlignWithBackground", BindingFlags.Instance | BindingFlags.NonPublic)?
                .Invoke(window, null);
        }
        catch { }
    }

    private static Window? GetForeground(VideoView view)
    {
        try
        {
            var prop = typeof(VideoView).GetProperty("ForegroundWindow",
                BindingFlags.Instance | BindingFlags.NonPublic);
            return prop?.GetValue(view) as Window;
        }
        catch
        {
            return null;
        }
    }
}
