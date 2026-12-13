using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TapDeck;

/// <summary>
/// TapDeck's own question and message box, dark like the rest of the app (Windows' MessageBox is light and plain).
/// </summary>
internal sealed class AskWindow : Window
{
    private AskWindow(Window owner, string message, string? yes, string no, bool danger)
    {
        Title = "TapDeck";
        Owner = owner;
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["Bg"];
        FontFamily = new FontFamily("Segoe UI");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);

        var panel = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 20 });

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0) };
        if (yes != null)
        {
            var ok = new Button { Content = yes, IsDefault = !danger, MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            ok.Style = (Style)Application.Current.Resources[danger ? "DangerFillButton" : "AccentButton"];
            ok.Click += (_, _) => DialogResult = true;
            buttons.Children.Add(ok);
        }
        var cancel = new Button { Content = no, IsCancel = true, IsDefault = yes == null || danger, MinWidth = 90 };
        cancel.Click += (_, _) => DialogResult = false;
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);

        Content = panel;
        // Enter answers the safe way when the question is about deleting something
        Loaded += (_, _) => (buttons.Children[danger ? buttons.Children.Count - 1 : 0] as Button)?.Focus();
    }

    /// <summary>Asks; true when the person chose <paramref name="yes"/>.</summary>
    public static bool Ask(Window owner, string message, string yes, bool danger = false) =>
        new AskWindow(owner, message, yes, "Cancel", danger).ShowDialog() == true;

    /// <summary>Tells something, with one OK button.</summary>
    public static void Tell(Window owner, string message) =>
        new AskWindow(owner, message, null, "OK", false).ShowDialog();
}
