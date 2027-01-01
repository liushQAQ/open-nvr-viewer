using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;

namespace OpenNvrViewer;

/// <summary>Small helper methods for building the dark-themed UI in code.</summary>
public static class Ui
{
    private static readonly Dictionary<string, Brush> BrushCache = new();
    private static readonly Dictionary<string, Style> StyleCache = new();

    public static Brush Res(string key)
    {
        if (BrushCache.TryGetValue(key, out var b)) return b;
        b = (Brush)Application.Current.FindResource(key);
        BrushCache[key] = b;
        return b;
    }

    public static Style Style(string key)
    {
        if (StyleCache.TryGetValue(key, out var s)) return s;
        s = (Style)Application.Current.FindResource(key);
        StyleCache[key] = s;
        return s;
    }

    public static SolidColorBrush Hex(string hex)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        return new SolidColorBrush(c);
    }

    public static TextBlock Txt(string text, double size = 13, string colorKey = "TextBrush", bool bold = false)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            Foreground = Res(colorKey),
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    public static Button Btn(string content, string? styleKey = null, string? tooltip = null, double? fontSize = null)
    {
        var b = new Button { Content = content };
        if (!string.IsNullOrEmpty(styleKey)) b.Style = Style(styleKey);
        if (!string.IsNullOrEmpty(tooltip)) b.ToolTip = tooltip;
        if (fontSize.HasValue) b.FontSize = fontSize.Value;
        return b;
    }

    public static StackPanel HStack(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static StackPanel VStack(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }

    public static Border Panel(UIElement child, Thickness padding, string bgKey = "PanelBrush", double radius = 8, string? borderKey = "LineBrush")
    {
        var b = new Border
        {
            Background = Res(bgKey),
            CornerRadius = new CornerRadius(radius),
            Padding = padding,
            Child = child
        };
        if (borderKey != null) b.BorderBrush = Res(borderKey);
        return b;
    }

    /// <summary>A small gray rotating spinner shown while a camera/playback stream connects.</summary>
    public static FrameworkElement Spinner(double size = 30, double thickness = 3)
    {
        var color = Res("MutedBrush");
        var canvas = new Canvas
        {
            Width = size,
            Height = size,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false
        };
        var track = new Ellipse
        {
            Width = size,
            Height = size,
            Stroke = color,
            StrokeThickness = thickness,
            Opacity = 0.22
        };
        canvas.Children.Add(track);

        double r = (size - thickness) / 2, cx = size / 2, cy = size / 2;
        double a0 = -Math.PI / 2, a1 = a0 + Math.PI * 0.62;
        var p0 = new Point(cx + r * Math.Cos(a0), cy + r * Math.Sin(a0));
        var p1 = new Point(cx + r * Math.Cos(a1), cy + r * Math.Sin(a1));
        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(p0, false, false);
            ctx.ArcTo(p1, new Size(r, r), 0, false, SweepDirection.Clockwise, true, false);
        }
        geo.Freeze();

        var arc = new Path
        {
            Data = geo,
            Stroke = color,
            StrokeThickness = thickness,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        var rotate = new RotateTransform(0, cx, cy);
        arc.RenderTransform = rotate;
        canvas.Children.Add(arc);

        var anim = new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1.05))
        {
            RepeatBehavior = RepeatBehavior.Forever
        };
        rotate.BeginAnimation(RotateTransform.AngleProperty, anim);
        return canvas;
    }

    public static Border Separator()
    {
        return new Border { Height = 1, Background = Res("LineBrush"), Margin = new Thickness(0, 8, 0, 8) };
    }

    public static Window MakeDialog(Window owner, string title, double width, double height)
    {
        return new Window
        {
            Title = title,
            Owner = owner,
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ResizeMode = ResizeMode.CanResizeWithGrip,
            MinWidth = Math.Min(width, 480),
            MinHeight = Math.Min(height, 300),
            Background = Res("BgBrush"),
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI"),
            ShowInTaskbar = false
        };
    }

    public static void ShowError(Window owner, string message)
    {
        MessageBox.Show(owner, message, Strings.T("app.title"), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    public static bool Confirm(Window owner, string message)
    {
        return MessageBox.Show(owner, message, Strings.T("app.title"), MessageBoxButton.OKCancel, MessageBoxImage.Question)
               == MessageBoxResult.OK;
    }
}
