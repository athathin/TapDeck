using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QRCoder;
using TapDeck.Services;

namespace TapDeck;

/// <summary>
/// "Pair a phone": a QR code for the phone app to scan, and a six-digit code to type when scanning isn't possible. Pairing is
/// only possible while this window is open, and for five minutes at most.
/// </summary>
internal sealed class PairWindow : Window
{
    private readonly Image _qr = new() { Width = 250, Height = 250 };
    private readonly TextBlock _code = new() { FontSize = 34, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, FontFamily = new FontFamily("Cascadia Mono, Consolas") };
    private readonly TextBlock _timer = new() { FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
    private readonly TextBlock _done = new() { FontSize = 18, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 12, 0, 0) };
    private readonly Button _renew = new() { Content = "Make a new code", HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
    private readonly StackPanel _codes = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime _untilUtc;

    public PairWindow()
    {
        Title = "Pair a phone";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["Bg"];
        FontFamily = new FontFamily("Segoe UI");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var muted = (Brush)Application.Current.Resources["Muted"];
        var panel = new StackPanel { Margin = new Thickness(28, 24, 28, 24) };
        panel.Children.Add(new TextBlock { Text = "Pair a phone", FontSize = 20, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "Open TapDeck on your phone, tap \"Add PC\" and scan this code. The phone must be on the same Wi-Fi as this PC.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = muted,
            FontSize = 13,
            Margin = new Thickness(0, 6, 0, 18)
        });

        _codes.Children.Add(new Border
        {
            Background = Brushes.White,
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = _qr
        });
        _codes.Children.Add(new TextBlock { Text = "Can't scan? Type this code in the app:", Foreground = muted, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 4) });
        _codes.Children.Add(_code);
        _codes.Children.Add(_timer);
        panel.Children.Add(_codes);

        _renew.Click += (_, _) => StartPairing();
        panel.Children.Add(_renew);
        panel.Children.Add(_done);

        var addresses = Server.HomeAddresses();
        panel.Children.Add(new TextBlock
        {
            Text = addresses.Count == 0
                ? "This PC doesn't seem to be on a home network, so the phone may not find it."
                : $"This PC: {Environment.MachineName}  ·  {string.Join(", ", addresses)}",
            Foreground = addresses.Count == 0 ? (Brush)Application.Current.Resources["Danger"] : muted,
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 18, 0, 0)
        });

        var close = new Button { Content = "Close", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0), IsCancel = true };
        close.Click += (_, _) => Close();
        panel.Children.Add(close);

        Content = panel;

        _tick.Tick += (_, _) => UpdateTimer();
        Pairing.Paired += OnPaired;
        Pairing.CodeChanged += OnCodeChanged;
        Closed += (_, _) =>
        {
            _tick.Stop();
            Pairing.Paired -= OnPaired;
            Pairing.CodeChanged -= OnCodeChanged;
            Pairing.Stop();
        };

        StartPairing();
    }

    private void StartPairing()
    {
        var (secret, code, until) = Pairing.Start();
        _untilUtc = until;

        string fingerprint;
        try
        {
            fingerprint = Certificate.Fingerprint();
        }
        catch (Exception ex)
        {
            Log.Write(ex, "certificate");
            fingerprint = "";
        }

        var link = Protocol.PairingLink(Environment.MachineName, Server.HomeAddresses(), Protocol.Port, fingerprint, secret);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
        var png = new PngByteQRCode(data).GetGraphic(8);

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        _qr.Source = image;
        RenderOptions.SetBitmapScalingMode(_qr, BitmapScalingMode.NearestNeighbor);

        ShowCode(code);
        _codes.Visibility = Visibility.Visible;
        _renew.Visibility = Visibility.Collapsed;
        _tick.Start();
        UpdateTimer();
    }

    private void ShowCode(string code) => _code.Text = $"{code[..3]} {code[3..]}";

    private void UpdateTimer()
    {
        var left = _untilUtc - DateTime.UtcNow;
        var muted = (Brush)Application.Current.Resources["Muted"];
        if (left <= TimeSpan.Zero)
        {
            _tick.Stop();
            Pairing.Stop();
            _codes.Visibility = Visibility.Collapsed;
            _renew.Visibility = Visibility.Visible;
            return;
        }

        _timer.Text = $"Works for {left.Minutes}:{left.Seconds:00} more";
        _timer.Foreground = muted;
    }

    private void OnCodeChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (Pairing.Current is { } current) ShowCode(current.Code);
    });

    private void OnPaired(string name) => Dispatcher.BeginInvoke(async () =>
    {
        _tick.Stop();
        _codes.Visibility = Visibility.Collapsed;
        _renew.Visibility = Visibility.Collapsed;
        _done.Text = $"✓  {name} is paired";
        _done.Foreground = (Brush)Application.Current.Resources["Good"];
        _done.Visibility = Visibility.Visible;
        await Task.Delay(1800);
        Close();
    });
}
