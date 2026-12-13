using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using TapDeck.Services;

namespace TapDeck;

/// <summary>
/// "Choose controls": every control TapDeck knows for the button's app (Photoshop's tools, Premiere's editing keys, Spotify's
/// playback…), grouped, with a tick for each. Controls the user made themselves are kept as they are.
/// </summary>
internal sealed class ChooseControlsWindow : Window
{
    private readonly List<(CatalogItem Item, CheckBox Box)> _choices = [];

    /// <summary>The ticked items, in the app's order (set when the user clicks Save).</summary>
    public List<CatalogItem>? Chosen { get; private set; }

    public ChooseControlsWindow(AppCatalog catalog, IReadOnlyCollection<ExtraControl> current)
    {
        Title = $"Controls for {catalog.Name}";
        Width = 560;
        Height = 640;
        MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (Brush)Application.Current.Resources["Bg"];
        FontFamily = new FontFamily("Segoe UI");
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.DarkTitleBar(this);
        var muted = (Brush)Application.Current.Resources["Muted"];

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 18) };

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new TextBlock { Text = $"Controls for {catalog.Name}", FontSize = 20, FontWeight = FontWeights.SemiBold });
        head.Children.Add(new TextBlock
        {
            Text = catalog.Items.Any(i => i.Focus)
                ? $"Switch on what you want when you hold the button on the phone. Shortcuts are {catalog.Name}'s defaults; TapDeck brings {catalog.Name} to the front before pressing them."
                : "Switch on what you want when you hold the button on the phone.",
            TextWrapping = TextWrapping.Wrap, Foreground = muted, FontSize = 13, Margin = new Thickness(0, 4, 0, 0)
        });
        DockPanel.SetDock(head, Dock.Top);
        root.Children.Add(head);

        var bottom = new DockPanel { Margin = new Thickness(0, 14, 0, 0), LastChildFill = false };
        var all = new Button { Content = "All", Margin = new Thickness(0, 0, 8, 0) };
        all.Click += (_, _) => _choices.ForEach(c => c.Box.IsChecked = true);
        var none = new Button { Content = "None", Margin = new Thickness(0, 0, 8, 0) };
        none.Click += (_, _) => _choices.ForEach(c => c.Box.IsChecked = false);
        var suggested = new Button { Content = "Suggested", ToolTip = "TapDeck's usual set" };
        suggested.Click += (_, _) => _choices.ForEach(c => c.Box.IsChecked = c.Item.Default);
        foreach (var b in new[] { all, none, suggested }) { DockPanel.SetDock(b, Dock.Left); bottom.Children.Add(b); }

        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        cancel.Click += (_, _) => Close();
        var save = new Button { Content = "Save", IsDefault = true, Style = (Style)Application.Current.Resources["AccentButton"] };
        save.Click += (_, _) =>
        {
            Chosen = _choices.Where(c => c.Box.IsChecked == true).Select(c => c.Item).ToList();
            DialogResult = true;
        };
        DockPanel.SetDock(cancel, Dock.Right);
        DockPanel.SetDock(save, Dock.Right);
        bottom.Children.Add(cancel);
        bottom.Children.Add(save);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var list = new StackPanel();
        foreach (var group in catalog.Items.GroupBy(i => i.Group))
        {
            list.Children.Add(new TextBlock { Text = group.Key, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = muted, Margin = new Thickness(0, 12, 0, 6) });
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
            foreach (var item in group)
            {
                var box = new CheckBox
                {
                    IsChecked = current.Any(item.Matches),
                    Margin = new Thickness(0, 3, 12, 3),
                    Content = new TextBlock
                    {
                        Inlines =
                        {
                            new System.Windows.Documents.Run(item.Label),
                            new System.Windows.Documents.Run(item.Keys.Length > 0 ? $"   {KeyPress.Display(item.Keys)}" : "") { Foreground = muted, FontSize = 12 }
                        }
                    }
                };
                System.Windows.Automation.AutomationProperties.SetName(box, item.Label);
                _choices.Add((item, box));
                grid.Children.Add(box);
            }
            list.Children.Add(grid);
        }
        root.Children.Add(new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });

        Content = root;
    }
}
