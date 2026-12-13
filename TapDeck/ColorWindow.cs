using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace TapDeck;

/// <summary>
/// "Choose a colour": a shade square, a hue bar and a #RRGGBB box, dark like the rest of the app (Windows' colour dialog is
/// light and old).
/// </summary>
internal sealed class ColorWindow : Window
{
    private const double SquareWidth = 260, SquareHeight = 170, BarHeight = 16;

    private double _hue, _sat = 1, _val = 1;
    private bool _typing;
    private readonly Border _square = new() { Width = SquareWidth, Height = SquareHeight, CornerRadius = new CornerRadius(8), Cursor = Cursors.Cross };
    private readonly Ellipse _squareMark = new() { Width = 14, Height = 14, Stroke = Brushes.White, StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Border _barMark = new() { Width = 6, Height = BarHeight + 6, CornerRadius = new CornerRadius(3), BorderBrush = Brushes.White, BorderThickness = new Thickness(2), IsHitTestVisible = false };
    private readonly Border _preview = new() { Width = 40, Height = 34, CornerRadius = new CornerRadius(8) };
    private readonly TextBox _hex = new() { Width = 110, VerticalContentAlignment = VerticalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly Button _save = new() { Content = "Use this colour", IsDefault = true, Margin = new Thickness(0, 0, 8, 0) };

    /// <summary>The chosen colour as #RRGGBB, once the person clicks "Use this colour".</summary>
    public string? Chosen { get; private set; }

    public ColorWindow(Window owner, string? start)
    {
        Title = "Choose a colour";
        Owner = owner;
        SizeToContent = SizeToContent.WidthAndHeight;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["Bg"];
        FontFamily = new FontFamily("Segoe UI");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        if (Parse(start) is { } c) (_hue, _sat, _val) = ToHsv(c);
        else (_hue, _sat, _val) = (262, 0.64, 1); // TapDeck's purple

        var panel = new StackPanel { Margin = new Thickness(22, 20, 22, 18) };

        // the square: the hue, whitened to the left and darkened downwards
        var layers = new Grid { Width = SquareWidth, Height = SquareHeight };
        layers.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new LinearGradientBrush(Colors.White, Color.FromArgb(0, 255, 255, 255), 0) });
        layers.Children.Add(new Border { CornerRadius = new CornerRadius(8), Background = new LinearGradientBrush(Color.FromArgb(0, 0, 0, 0), Colors.Black, 90) });
        var squareCanvas = new Canvas { ClipToBounds = false };
        squareCanvas.Children.Add(_squareMark);
        layers.Children.Add(squareCanvas);
        _square.Child = layers;
        System.Windows.Automation.AutomationProperties.SetName(_square, "Shade");
        Drag(_square, p =>
        {
            _sat = Math.Clamp(p.X / SquareWidth, 0, 1);
            _val = 1 - Math.Clamp(p.Y / SquareHeight, 0, 1);
            Refresh();
        });
        panel.Children.Add(_square);

        // the hue bar
        var rainbow = new GradientStopCollection();
        for (var i = 0; i <= 6; i++) rainbow.Add(new GradientStop(FromHsv(i * 60 % 360, 1, 1), i / 6.0));
        var bar = new Border
        {
            Width = SquareWidth, Height = BarHeight, CornerRadius = new CornerRadius(BarHeight / 2), Margin = new Thickness(0, 14, 0, 0),
            Background = new LinearGradientBrush(rainbow, 0), Cursor = Cursors.Hand
        };
        var barCanvas = new Canvas();
        barCanvas.Children.Add(_barMark);
        bar.Child = barCanvas;
        System.Windows.Automation.AutomationProperties.SetName(bar, "Hue");
        Drag(bar, p =>
        {
            _hue = Math.Clamp(p.X / SquareWidth, 0, 1) * 359.9;
            Refresh();
        });
        panel.Children.Add(bar);

        // preview + hex
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 16, 0, 0) };
        row.Children.Add(_preview);
        row.Children.Add(new TextBlock { Text = "Colour code", Foreground = (Brush)Application.Current.Resources["Muted"], FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 8, 0) });
        System.Windows.Automation.AutomationProperties.SetName(_hex, "Colour code");
        _hex.TextChanged += (_, _) =>
        {
            if (_typing || Parse(_hex.Text) is not { } typed) return;
            (_hue, _sat, _val) = ToHsv(typed);
            _typing = true;
            Refresh();
            _typing = false;
        };
        row.Children.Add(_hex);
        panel.Children.Add(row);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        _save.Style = (Style)Application.Current.Resources["AccentButton"];
        _save.Click += (_, _) => { Chosen = Hex(FromHsv(_hue, _sat, _val)); DialogResult = true; };
        buttons.Children.Add(_save);
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = panel;
        Refresh();
    }

    /// <summary>Follows the mouse while the button is held on <paramref name="target"/>.</summary>
    private static void Drag(FrameworkElement target, Action<Point> moved)
    {
        target.MouseLeftButtonDown += (_, e) => { target.CaptureMouse(); moved(e.GetPosition(target)); };
        target.MouseMove += (_, e) => { if (target.IsMouseCaptured) moved(e.GetPosition(target)); };
        target.MouseLeftButtonUp += (_, _) => target.ReleaseMouseCapture();
    }

    private void Refresh()
    {
        var colour = FromHsv(_hue, _sat, _val);
        _square.Background = new SolidColorBrush(FromHsv(_hue, 1, 1));
        Canvas.SetLeft(_squareMark, _sat * SquareWidth - 7);
        Canvas.SetTop(_squareMark, (1 - _val) * SquareHeight - 7);
        _squareMark.Stroke = _val > 0.6 && _sat < 0.4 ? Brushes.Black : Brushes.White;
        Canvas.SetLeft(_barMark, _hue / 360 * SquareWidth - 3);
        Canvas.SetTop(_barMark, -3);
        _barMark.Background = new SolidColorBrush(FromHsv(_hue, 1, 1));
        _preview.Background = new SolidColorBrush(colour);
        if (!_typing) _hex.Text = Hex(colour);
    }

    /// <summary>"#RRGGBB" (or "RRGGBB") → colour; null for anything else.</summary>
    public static Color? Parse(string? text)
    {
        var t = text?.Trim().TrimStart('#') ?? "";
        if (t.Length != 6 || !int.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v)) return null;
        return Color.FromRgb((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static Color FromHsv(double h, double s, double v)
    {
        var c = v * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = v - c;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var d = max - min;
        var h = d == 0 ? 0 : max == r ? 60 * ((g - b) / d % 6) : max == g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4);
        if (h < 0) h += 360;
        return (h, max == 0 ? 0 : d / max, max);
    }
}
