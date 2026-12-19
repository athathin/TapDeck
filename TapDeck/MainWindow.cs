using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using TapDeck.Services;
using IOPath = System.IO.Path;

namespace TapDeck;

/// <summary>
/// The deck editor: the grid of slots on the left (click to select, drag to move, drop a program or shortcut from Explorer onto
/// one), the selected button's settings on the right, and the paired phones below them. Every change is saved at once and phones
/// see it within a moment.
/// </summary>
internal sealed class MainWindow : Window
{
    private const double MaxTileSize = 104;
    private const double MinTileSize = 56;
    private double _tileSize = MaxTileSize;
    private Size _deckSpace;
    private const string SlotFormat = "TapDeck.Slot";

    private readonly UniformGrid _grid = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly WrapPanel _tabs = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 14) };
    private readonly StackPanel _editor = new();
    private readonly StackPanel _phones = new();
    private readonly TextBlock _columnsText = new() { Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
    private readonly TextBlock _rowsText = new() { Width = 28, TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
    private readonly TextBlock _hiddenNote = new() { Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 12 };
    private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _toast = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new Thickness(16, 0, 16, 0) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    private readonly DispatcherTimer _commitTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };

    private int _selected = -1;
    /// <summary>The page shown in the editor (its id; "" until the deck is first read).</summary>
    private string _page = "";
    private string? _renaming;
    private string? _editingId;
    private TextBox? _labelBox, _targetBox, _argsBox;
    private Border? _preview;
    private Point _dragStart;
    private int _dragSlot = -1;
    private bool _tileClicked;
    private PairWindow? _pairWindow;

    public MainWindow()
    {
        Title = "TapDeck";
        Width = 1180;
        Height = 720;
        MinWidth = 860;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = R("Bg");
        Foreground = R("Text");
        FontFamily = new FontFamily("Segoe UI");
        UseLayoutRounding = true;
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/icon.ico"));
        App.TitleBar(this);

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = Header();
        root.Children.Add(header);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(360) });
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        var deckArea = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24) };
        deckArea.Children.Add(_tabs);
        deckArea.Children.Add(_grid);
        deckArea.Children.Add(_hiddenNote);
        var deckScroll = new ScrollViewer
        {
            Content = deckArea,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.Transparent
        };
        // a click on the empty space around the grid clears the selection (a tile's click says it was one)
        deckScroll.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler((_, _) =>
        {
            if (_tileClicked) _tileClicked = false;
            else Select(-1);
        }), handledEventsToo: true);
        // the slots shrink to fit the space (a wide or tall grid on a small window); they only scroll below their smallest size
        deckScroll.SizeChanged += (_, e) =>
        {
            _deckSpace = e.NewSize;
            if (Math.Abs(TileSizeFor(DeckStore.Snapshot()) - _tileSize) >= 1) BuildGrid();
        };
        body.Children.Add(deckScroll);

        var side = new StackPanel { Margin = new Thickness(20) };
        side.Children.Add(_editor);
        side.Children.Add(new Border { Height = 1, Background = R("Line"), Margin = new Thickness(0, 22, 0, 18) });
        side.Children.Add(_phones);
        var sideBorder = new Border
        {
            Background = R("Panel"),
            BorderBrush = R("Line"),
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }
        };
        Grid.SetColumn(sideBorder, 1);
        body.Children.Add(sideBorder);

        var footer = Footer();
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;

        _commitTimer.Tick += (_, _) => Commit();
        _toastTimer.Tick += (_, _) => { _toast.Text = ""; _toastTimer.Stop(); };

        DeckStore.Changed += OnDeckChanged;
        // a new look: the rest has been swapped already; the tiles' own colours are mixed with the card's again, and the
        // editor is built again (its colour circles are the phone's colours, which no look changes)
        DeckUpdates.Theme.Changed += () => { Commit(); BuildGrid(); BuildEditor(); };
        Devices.Changed += OnDevicesChanged;
        if (App.Server is { } server) server.Pressed += OnPressed;

        PreviewKeyDown += OnKey;
        Deactivated += (_, _) => Commit();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Commit(); };

        BuildGrid();
        BuildEditor();
        BuildPhones();
        UpdateStatus();
    }

    private static Brush R(string key) => (Brush)Application.Current.Resources[key];

    // ---------- header and footer ----------

    private UIElement Header()
    {
        var bar = new DockPanel { Margin = new Thickness(24, 18, 24, 10), LastChildFill = false };

        var title = new StackPanel { Orientation = Orientation.Horizontal };
        title.Children.Add(new Image { Source = new BitmapImage(new Uri("pack://application:,,,/Assets/icon-256.png")), Width = 30, Height = 30 });
        title.Children.Add(new TextBlock { Text = "TapDeck", FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(title, Dock.Left);
        bar.Children.Add(title);

        var pair = new Button { Content = "Pair a phone", Style = (Style)Application.Current.Resources["AccentButton"] };
        pair.Click += (_, _) => OpenPairing();
        DockPanel.SetDock(pair, Dock.Right);
        bar.Children.Add(pair);

        // the deck as a file: a backup, or to take it to another PC
        var deckButton = new Button { Content = "Deck ▾", Margin = new Thickness(0, 0, 12, 0) };
        AutomationName(deckButton, "Deck menu");
        var deckMenu = new ContextMenu { PlacementTarget = deckButton, Placement = PlacementMode.Bottom };
        var export = new MenuItem { Header = "Save the deck to a file…" };
        export.Click += (_, _) => ExportDeck();
        var import = new MenuItem { Header = "Load a deck from a file…" };
        import.Click += (_, _) => ImportDeck();
        deckMenu.Items.Add(export);
        deckMenu.Items.Add(import);
        // earlier decks, kept by themselves (Backups): listed afresh each time the menu opens
        var earlier = new MenuItem { Header = "Go back to an earlier deck" };
        deckMenu.Items.Add(earlier);
        deckMenu.Opened += (_, _) =>
        {
            earlier.Items.Clear();
            var all = Backups.All();
            foreach (var backup in all)
            {
                var when = backup.Time.Date == DateTime.Today ? $"Today, {backup.Time:HH:mm}"
                         : backup.Time.Date == DateTime.Today.AddDays(-1) ? $"Yesterday, {backup.Time:HH:mm}"
                         : $"{backup.Time:d MMM, HH:mm}";
                var item = new MenuItem { Header = when };
                item.Click += (_, _) => RestoreBackup(backup);
                earlier.Items.Add(item);
            }
            if (all.Count == 0) earlier.Items.Add(new MenuItem { Header = "None yet (made by itself as you change the deck)", IsEnabled = false });
            earlier.Items.Add(new Separator());
            var folder = new MenuItem { Header = "Open the backups folder" };
            folder.Click += (_, _) =>
            {
                Directory.CreateDirectory(Backups.Folder);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{Backups.Folder}\"") { UseShellExecute = true });
            };
            earlier.Items.Add(folder);
        };
        deckButton.Click += (_, _) => deckMenu.IsOpen = true;
        DockPanel.SetDock(deckButton, Dock.Right);
        bar.Children.Add(deckButton);

        var size = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        size.Children.Add(Stepper("Columns", _columnsText, d => d.Columns--, d => d.Columns++));
        size.Children.Add(new Border { Width = 18 });
        size.Children.Add(Stepper("Rows", _rowsText, d => d.Rows--, d => d.Rows++));
        DockPanel.SetDock(size, Dock.Right);
        bar.Children.Add(size);

        return bar;
    }

    private UIElement Stepper(string name, TextBlock value, Action<Deck> less, Action<Deck> more)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(new TextBlock { Text = name, Foreground = R("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0), FontSize = 13 });

        var minus = new Button { Content = "−", Padding = new Thickness(10, 3, 10, 5), FontSize = 15, ToolTip = $"Fewer {name.ToLowerInvariant()}" };
        minus.Click += (_, _) => { Commit(); DeckStore.Update(less); };
        var plus = new Button { Content = "+", Padding = new Thickness(10, 3, 10, 5), FontSize = 15, ToolTip = $"More {name.ToLowerInvariant()}" };
        plus.Click += (_, _) => { Commit(); DeckStore.Update(more); };
        AutomationName(minus, $"Fewer {name.ToLowerInvariant()}");
        AutomationName(plus, $"More {name.ToLowerInvariant()}");

        panel.Children.Add(minus);
        panel.Children.Add(value);
        panel.Children.Add(plus);
        return panel;
    }

    private static void AutomationName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private UIElement Footer()
    {
        var bar = new DockPanel { Margin = new Thickness(24, 8, 24, 10) };

        var settings = new Button { Content = "Settings", VerticalAlignment = VerticalAlignment.Center };
        AutomationName(settings, "Settings");
        settings.Click += (_, _) => ShowSettings();
        DockPanel.SetDock(settings, Dock.Right);
        bar.Children.Add(settings);

        DockPanel.SetDock(_toast, Dock.Right);
        bar.Children.Add(_toast);
        bar.Children.Add(_status);

        return new Border { Background = R("Panel"), BorderBrush = R("Line"), BorderThickness = new Thickness(0, 1, 0, 0), Child = bar };
    }

    /// <summary>The settings window (the same in every Deck app): General, then Appearance, System and Support.</summary>
    public void ShowSettings() => DeckUpdates.SettingsKit.Show(this, null,
        new DeckUpdates.SettingsSection("General", "\uE713", () => DeckUpdates.SettingsKit.Stack(
            DeckUpdates.SettingsKit.Heading("Starting TapDeck", first: true),
            DeckUpdates.SettingsKit.Switch("Launch TapDeck when Windows starts", "It waits in the system tray, ready for the phone.",
                App.StartsWithWindows, v => App.StartsWithWindows = v))));

    private void UpdateStatus()
    {
        if (App.ServerProblem is { } problem)
        {
            _status.Text = problem;
            _status.Foreground = R("Danger");
            return;
        }

        var addresses = Server.HomeAddresses();
        _status.Foreground = R("Muted");
        _status.Text = addresses.Count == 0
            ? "This PC isn't on a home network right now, so phones can't reach it."
            : $"Ready for phones on your home network  ·  {Environment.MachineName}  ·  {addresses[0]}:{Protocol.Port}";
    }

    private void OnPressed(string label, string done, string? error)
    {
        Toast(error is null ? $"{done} from a phone" : $"{Shown(label)}: {error}", error is null);
    }

    private static string Shown(string label) => ButtonActions.Shown(label);

    // ---------- the grid ----------

    private string _phonesPages = "";

    private void OnDeckChanged() => Dispatcher.BeginInvoke(() =>
    {
        BuildGrid();
        // (the phones' page choices list the pages: again when they were added, renamed or removed)
        var pagesNow = string.Join("|", DeckStore.Snapshot().Pages.Select(p => p.Id + ":" + p.Name));
        if (pagesNow != _phonesPages) BuildPhones();
        // the selected slot may have been hidden by a smaller grid
        var deck = DeckStore.Snapshot();
        if (_selected >= 0 && (_selected / Deck.MaxColumns >= deck.Rows || _selected % Deck.MaxColumns >= deck.Columns))
            Select(-1);
        else if (_editingId is not null && deck.Buttons.All(b => b.Id != _editingId))
            BuildEditor();
        else
            UpdatePreview();
    });

    /// <summary>The page shown (the first one when the one shown was deleted).</summary>
    private string PageOf(Deck deck)
    {
        if (deck.Pages.All(p => p.Id != _page)) _page = deck.Pages[0].Id;
        return _page;
    }

    private void BuildGrid()
    {
        var deck = DeckStore.Snapshot();
        var page = PageOf(deck);
        BuildTabs(deck);
        _tileSize = TileSizeFor(deck);
        _grid.Children.Clear();
        _grid.Columns = deck.Columns;
        _grid.Rows = deck.Rows;
        _columnsText.Text = deck.Columns.ToString();
        _rowsText.Text = deck.Rows.ToString();

        for (var row = 0; row < deck.Rows; row++)
            for (var column = 0; column < deck.Columns; column++)
            {
                var slot = row * Deck.MaxColumns + column;
                _grid.Children.Add(Tile(slot, deck.At(page, slot), deck));
            }

        var hidden = deck.Buttons.Count(b => b.Page == page && !deck.IsVisible(b));
        _hiddenNote.Text = hidden == 0 ? "" : $"{hidden} button{(hidden == 1 ? " is" : "s are")} outside the grid. Make the grid bigger to see {(hidden == 1 ? "it" : "them")} again.";
        _hiddenNote.Foreground = R("Muted");
    }

    /// <summary>The biggest slot (up to 104 px) with which the whole grid fits the space left of the panel.</summary>
    private double TileSizeFor(Deck deck)
    {
        if (_deckSpace.Width <= 0 || _deckSpace.Height <= 0) return MaxTileSize;
        const double around = 24 * 2 + 4, gap = 12, note = 34 + 50;
        var byWidth = (_deckSpace.Width - around) / deck.Columns - gap;
        var byHeight = (_deckSpace.Height - around - note) / deck.Rows - gap;
        return Math.Floor(Math.Clamp(Math.Min(byWidth, byHeight), MinTileSize, MaxTileSize));
    }

    private FrameworkElement Tile(int slot, DeckButton? button, Deck deck)
    {
        var selected = slot == _selected;
        var tile = new Border
        {
            Width = _tileSize,
            Height = _tileSize,
            Margin = new Thickness(6),
            CornerRadius = new CornerRadius(16),
            Background = button is null ? Brushes.Transparent : TileBackground(button),
            BorderBrush = selected ? R("Accent") : button is null ? Brushes.Transparent : R("Line"),
            BorderThickness = new Thickness(selected ? 2 : 1),
            Cursor = Cursors.Hand,
            AllowDrop = true,
            Tag = slot,
            Focusable = false
        };

        if (button is null)
        {
            var grid = new Grid();
            grid.Children.Add(new Rectangle
            {
                Stroke = selected ? Brushes.Transparent : R("Line"),
                StrokeThickness = 1.5,
                StrokeDashArray = [4, 3],
                RadiusX = 16,
                RadiusY = 16
            });
            grid.Children.Add(new TextBlock { Text = "+", FontSize = 26, Foreground = R("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            tile.Child = grid;
            tile.ToolTip = "Empty: click to add a button, or drop a program here";
            AutomationName(tile, $"Empty slot, row {slot / Deck.MaxColumns + 1}, column {slot % Deck.MaxColumns + 1}");
        }
        else
        {
            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6) };
            stack.Children.Add(Picture(button, Math.Round(_tileSize * 0.46)));
            stack.Children.Add(new TextBlock
            {
                Text = button.Label,
                FontSize = _tileSize < 80 ? 11 : 12,
                Margin = new Thickness(0, _tileSize < 80 ? 4 : 8, 0, 0),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            tile.Child = stack;
            tile.ToolTip = button.Kind != ButtonKinds.Open ? ButtonKinds.LabelOf(button.Kind)
                         : string.IsNullOrWhiteSpace(button.Target) ? "Doesn't open anything yet" : button.Target;
            AutomationName(tile, $"Button {button.Label}, row {slot / Deck.MaxColumns + 1}, column {slot % Deck.MaxColumns + 1}");

            var menu = new ContextMenu();
            var tryIt = new MenuItem { Header = "Try it on this PC" };
            tryIt.Click += (_, _) => TryButton(button.Id);
            var remove = new MenuItem { Header = new TextBlock { Text = "Remove", Foreground = DeckUpdates.Theme.Brush("#FF8A8E") } };
            remove.Click += (_, _) => RemoveButton(button.Id);
            if (CanTry(button)) menu.Items.Add(tryIt);
            var duplicate = new MenuItem { Header = "Duplicate" };
            duplicate.Click += (_, _) => DuplicateButton(button.Id);
            menu.Items.Add(duplicate);
            if (deck.Pages.Count > 1)
            {
                var moveTo = new MenuItem { Header = "Move to page" };
                foreach (var other in deck.Pages.Where(p => p.Id != button.Page))
                {
                    var item = new MenuItem { Header = PageName(deck, other) };
                    item.Click += (_, _) => MoveToPage(button.Id, other.Id);
                    moveTo.Items.Add(item);
                }
                menu.Items.Add(moveTo);
            }
            menu.Items.Add(remove);
            tile.ContextMenu = menu;
        }

        tile.MouseEnter += (_, _) => { if (button is not null && slot != _selected) tile.Background = R("CardHover"); };
        tile.MouseLeave += (_, _) => { if (button is not null) tile.Background = TileBackground(button); };

        tile.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            _tileClicked = true;
            _dragStart = e.GetPosition(this);
            _dragSlot = button is null ? -1 : slot;
            Select(slot);
        };
        tile.MouseMove += (_, e) =>
        {
            if (_dragSlot != slot || e.LeftButton != MouseButtonState.Pressed) return;
            var moved = e.GetPosition(this) - _dragStart;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;

            _dragSlot = -1;
            DragDrop.DoDragDrop(tile, new DataObject(SlotFormat, slot), DragDropEffects.Move);
        };
        tile.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(SlotFormat) ? DragDropEffects.Move
                      : e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy
                      : DragDropEffects.None;
            e.Handled = true;
        };
        tile.DragEnter += (_, _) => tile.BorderBrush = R("Accent");
        tile.DragLeave += (_, _) => tile.BorderBrush = slot == _selected ? R("Accent") : button is null ? Brushes.Transparent : R("Line");
        tile.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(SlotFormat) is int from)
                MoveButton(from, slot);
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
                PlaceFile(slot, files[0]);
        };

        return tile;
    }

    /// <summary>The tile's colour: the one chosen for the key (as the phone shows it: mixed into the dark), or the usual.</summary>
    private static Brush TileBackground(DeckButton button)
    {
        if (button.Color is not { } hex) return R("Card");
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            var card = ((SolidColorBrush)R("Card")).Color;
            static byte Mix(byte a, byte b) => (byte)(a + (b - a) * 0.35);
            return new SolidColorBrush(Color.FromRgb(Mix(card.R, c.R), Mix(card.G, c.G), Mix(card.B, c.B)));
        }
        catch (FormatException) { return R("Card"); }
    }

    /// <summary>The button's picture, or its first letter on a coloured square when it has none.</summary>
    private static FrameworkElement Picture(DeckButton button, double size)
    {
        if (Icons.Image(button) is { } image)
            return new Image { Source = image, Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center };

        // power, sound, info…: the same symbol the phone draws
        var glyph = ButtonKinds.Glyph(ButtonKinds.Symbol(button, null));
        var letter = button.Label.Trim() is { Length: > 0 } l ? char.ToUpperInvariant(l[0]).ToString() : "?";
        if (glyph is not null)
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 4),
                Background = new LinearGradientBrush(Color.FromRgb(124, 92, 255), Color.FromRgb(32, 150, 243), 45),
                HorizontalAlignment = HorizontalAlignment.Center,
                Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size * 0.48, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
            };
        return new Border
        {
            Width = size,
            Height = size,
            CornerRadius = new CornerRadius(size / 4),
            Background = new LinearGradientBrush(Color.FromRgb(124, 92, 255), Color.FromRgb(32, 150, 243), 45),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock { Text = letter, FontSize = size * 0.5, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
    }

    private void Select(int slot)
    {
        if (slot == _selected) return;
        Commit();
        _selected = slot;
        BuildGrid();
        BuildEditor();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox) return;

        if (e.Key == Key.Delete && _editingId is { } id)
        {
            RemoveButton(id);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Select(-1);
            e.Handled = true;
        }
    }

    // ---------- changing buttons ----------

    private void PlaceFile(int slot, string path)
    {
        Commit();
        var page = _page;
        DeckStore.Update(d =>
        {
            if (d.At(page, slot) is { } old)
            {
                Icons.Forget(old.IconFile);
                d.Buttons.Remove(old);
            }
            d.Buttons.Add(new DeckButton { Page = page, Slot = slot, Label = NiceName(path), Target = PackagedApps.AppsFolderLink(path) ?? path });
        });
        _selected = -1;
        Select(slot);
    }

    private void MoveButton(int from, int to)
    {
        if (from == to) return;
        Commit();
        var page = _page;
        DeckStore.Update(d =>
        {
            var a = d.At(page, from);
            var b = d.At(page, to);
            if (a is not null) a.Slot = to;
            if (b is not null) b.Slot = from;
        });
        _selected = -1;
        Select(to);
    }

    private void RemoveButton(string id)
    {
        _commitTimer.Stop();
        DeckStore.Update(d =>
        {
            if (d.Buttons.FirstOrDefault(b => b.Id == id) is { } b)
            {
                Icons.Forget(b.IconFile);
                d.Buttons.Remove(b);
            }
        });
        _editingId = null;
        BuildGrid();
        BuildEditor();
    }

    /// <summary>
    /// "Try it on this PC" is offered for the kinds that are safe to try from here: not power, screens (they change the PC's
    /// state in a big way), key presses (they would go to this window) or info tiles.
    /// </summary>
    private static bool CanTry(DeckButton b) => b.Kind is ButtonKinds.Open or ButtonKinds.Multi or ButtonKinds.Output or ButtonKinds.Toggle or ButtonKinds.Volume;

    /// <summary>Does what the button does, here (not for power buttons and info tiles: those are only tried from the phone).</summary>
    private async void TryButton(string id)
    {
        Commit();
        if (DeckStore.Find(id) is not { } button || !CanTry(button)) return;

        var result = await ButtonActions.PressAsync(button, Dispatcher);
        Toast(result.Error is null ? result.Done : $"{Shown(button.Label)}: {result.Error}", result.Error is null);
        if (button.Kind == ButtonKinds.Output) BuildEditor();   // ("playing now" moved)
    }
    private void Toast(string text, bool good)
    {
        _toast.Text = text;
        _toast.Foreground = good ? R("Good") : R("Danger");
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    /// <summary>A copy of the button in the next empty slot of its page (its chosen picture copied too).</summary>
    private void DuplicateButton(string id)
    {
        Commit();
        int? placed = null;
        DeckStore.Update(d =>
        {
            if (d.Buttons.FirstOrDefault(b => b.Id == id) is not { } b || d.FreeSlot(b.Page) is not { } slot) return;
            var copy = b.Copy();
            copy.Id = new DeckButton().Id;
            copy.Slot = slot;
            copy.Controls = b.Controls?.Select(c => { var cc = c.Copy(); cc.Id = new ExtraControl().Id; return cc; }).ToList();
            if (b.IconFile is { } file && File.Exists(file))
            {
                try { copy.IconFile = Icons.Import(file, copy.Id); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { copy.IconFile = null; }
            }
            d.Buttons.Add(copy);
            placed = slot;
        });

        if (placed is { } at) Select(at);
        else Toast("This page is full: make the grid bigger or free a slot to copy a button.", false);
    }

    /// <summary>A friendly name for a program: its description ("Notepad") or else the file's name without ".exe".</summary>
    internal static string NiceName(string path)
    {
        var name = IOPath.GetFileNameWithoutExtension(path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(name)) name = path;

        if (path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(path);
                var described = (info.FileDescription ?? "").Trim();
                if (described.Length is > 1 and <= 32 && !described.Contains('\\')) return described;
            }
            catch { }
        }

        return name.Length > 32 ? name[..32] : name;
    }

    // ---------- the editor on the right ----------

    private static TextBlock Heading(string text) => new() { Text = text, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };

    private static TextBlock Caption(string text) => new() { Text = text, FontSize = 12, Foreground = R("Muted"), Margin = new Thickness(0, 14, 0, 6) };

    private static TextBlock Hint(string text) => new() { Text = text, FontSize = 12, Foreground = R("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };

    private void BuildEditor()
    {
        _editor.Children.Clear();
        _labelBox = _targetBox = _argsBox = null;
        _preview = null;

        var deck = DeckStore.Snapshot();
        var button = _selected >= 0 ? deck.At(PageOf(deck), _selected) : null;
        _editingId = button?.Id;

        if (_selected < 0)
        {
            _editor.Children.Add(Heading("Your deck"));
            _editor.Children.Add(Hint("Click a slot to set up a button. Each button opens a program, a game, a file or a link on this PC when you tap it on your phone."));
            _editor.Children.Add(Hint("Tip: drag a program or shortcut from Explorer, the desktop or the Start menu onto a slot. Drag a button to move it."));
            _editor.Children.Add(Hint("Pages: click + above the grid to add one (Games, Work…). On the phone, swipe or tap the page names. Drag a button onto a page name to move it there; right-click a page name to rename, move or delete it."));
            BuildPageSettings(deck);
            return;
        }

        if (button is null)
        {
            _editor.Children.Add(Heading("Empty slot"));
            _editor.Children.Add(Hint("Pick what this button opens, or drag a program, shortcut or file from Explorer onto the slot."));

            var browse = new Button { Content = "Browse for a program…", Style = (Style)Application.Current.Resources["AccentButton"], Margin = new Thickness(0, 16, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            browse.Click += (_, _) =>
            {
                if (BrowseForTarget() is { } path) PlaceFile(_selected, path);
            };
            _editor.Children.Add(browse);

            var link = new Button { Content = "Add a link (steam://, https://…)", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            link.Click += (_, _) =>
            {
                var slot = _selected;
                var page = _page;
                DeckStore.Update(d => d.Buttons.Add(new DeckButton { Page = page, Slot = slot, Label = "New button" }));
                BuildEditor();
                BuildGrid();
                _targetBox?.Focus();
            };
            _editor.Children.Add(link);

            // the other kinds: several things at once, sound output, power, info tiles
            var other = new Button { Content = "Something else ▾", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            var otherMenu = new ContextMenu { PlacementTarget = other, Placement = PlacementMode.Bottom };
            foreach (var (kind, text) in ButtonKinds.All.Skip(1))
            {
                var item = new MenuItem { Header = text };
                item.Click += (_, _) => AddButtonOfKind(kind);
                otherMenu.Items.Add(item);
            }
            other.Click += (_, _) => otherMenu.IsOpen = true;
            _editor.Children.Add(other);
            return;
        }

        var top = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
        _preview = new Border { Width = 64, Height = 64, Child = Picture(button, 64) };
        top.Children.Add(_preview);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) };
        titles.Children.Add(new TextBlock { Text = "Button", FontSize = 18, FontWeight = FontWeights.SemiBold });
        titles.Children.Add(new TextBlock { Text = $"Row {_selected / Deck.MaxColumns + 1}, column {_selected % Deck.MaxColumns + 1}", FontSize = 12, Foreground = R("Muted") });
        top.Children.Add(titles);
        _editor.Children.Add(top);

        _editor.Children.Add(Caption("What it does"));
        var kinds = new ComboBox { ItemsSource = ButtonKinds.All.Select(k => k.Label).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(ButtonKinds.All, k => k.Kind == button.Kind)) };
        AutomationName(kinds, "What it does");
        kinds.SelectionChanged += (_, _) =>
        {
            if (kinds.SelectedIndex >= 0 && ButtonKinds.All[kinds.SelectedIndex].Kind != button.Kind)
                ChangeKind(button.Id, ButtonKinds.All[kinds.SelectedIndex].Kind);
        };
        _editor.Children.Add(kinds);

        _editor.Children.Add(Caption("Label"));
        _labelBox = new TextBox { Text = button.Label, MaxLength = 32 };
        AutomationName(_labelBox, "Label");
        _labelBox.TextChanged += (_, _) => Changed();
        _editor.Children.Add(_labelBox);

        switch (button.Kind)
        {
            case ButtonKinds.Multi: BuildStepsEditor(button); break;
            case ButtonKinds.Keys: BuildKeysEditor(button); break;
            case ButtonKinds.Toggle: BuildToggleEditor(button); break;
            case ButtonKinds.Volume: BuildVolumeEditor(button); break;
            case ButtonKinds.Display: BuildDisplayEditor(button); break;
            case ButtonKinds.Output: BuildOutputEditor(button); break;
            case ButtonKinds.Power: BuildPowerEditor(button); break;
            case ButtonKinds.Info: BuildInfoEditor(button); break;
            default: BuildOpenEditor(button); break;
        }
        if (button.Kind != ButtonKinds.Info) BuildPictureEditor(button);
        BuildLooksEditor(button);
        if (button.Kind == ButtonKinds.Open)
        {
            BuildAppEditor(button);
            BuildControlsEditor(button);
        }

        var actions = new WrapPanel { Margin = new Thickness(0, 18, 0, 0) };
        if (CanTry(button))
        {
            var tryIt = new Button { Content = "Try it on this PC", Style = (Style)Application.Current.Resources["AccentButton"], Margin = new Thickness(0, 0, 8, 8) };
            tryIt.Click += (_, _) => TryButton(button.Id);
            actions.Children.Add(tryIt);
        }
        var duplicate = new Button { Content = "Duplicate", Margin = new Thickness(0, 0, 8, 8) };
        duplicate.Click += (_, _) => DuplicateButton(button.Id);
        actions.Children.Add(duplicate);
        var removeButton = new Button { Content = "Remove button", Style = (Style)Application.Current.Resources["DangerButton"], Margin = new Thickness(0, 0, 8, 8) };
        removeButton.Click += (_, _) => RemoveButton(button.Id);
        actions.Children.Add(removeButton);
        _editor.Children.Add(actions);
    }

    /// <summary>An "open" button: what it opens and with which arguments.</summary>
    private void BuildOpenEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Opens"));
        var targetRow = new DockPanel();
        var browseTarget = new Button { Content = "Browse…", Margin = new Thickness(8, 0, 0, 0) };
        browseTarget.Click += (_, _) =>
        {
            if (BrowseForTarget() is not { } path || _targetBox is null || _labelBox is null) return;
            _targetBox.Text = path;
            if (string.IsNullOrWhiteSpace(_labelBox.Text) || _labelBox.Text == "New button") _labelBox.Text = NiceName(path);
            Commit();
        };
        DockPanel.SetDock(browseTarget, Dock.Right);
        targetRow.Children.Add(browseTarget);
        _targetBox = new TextBox { Text = button.Target };
        AutomationName(_targetBox, "Opens");
        _targetBox.TextChanged += (_, _) => Changed();
        targetRow.Children.Add(_targetBox);
        _editor.Children.Add(targetRow);
        _editor.Children.Add(Hint("A program, shortcut or file on this PC, or a link such as steam://rungameid/730."));

        _editor.Children.Add(Caption("Arguments (optional)"));
        _argsBox = new TextBox { Text = button.Arguments };
        AutomationName(_argsBox, "Arguments");
        _argsBox.TextChanged += (_, _) => Changed();
        _editor.Children.Add(_argsBox);
    }

    private void BuildPictureEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Picture"));
        var pictures = new WrapPanel();
        var choose = new Button { Content = "Choose picture…", Margin = new Thickness(0, 0, 8, 8) };
        choose.Click += (_, _) => ChoosePicture(button.Id);
        pictures.Children.Add(choose);
        if (button.IconFile is not null)
        {
            var reset = new Button { Content = button.Kind is ButtonKinds.Open or ButtonKinds.Multi ? "Use the program's icon" : "Use TapDeck's symbol", Margin = new Thickness(0, 0, 8, 8) };
            reset.Click += (_, _) =>
            {
                DeckStore.Update(d =>
                {
                    if (d.Buttons.FirstOrDefault(b => b.Id == button.Id) is { } b)
                    {
                        Icons.Forget(b.IconFile);
                        b.IconFile = null;
                    }
                });
                BuildEditor();
            };
            pictures.Children.Add(reset);
        }
        _editor.Children.Add(pictures);
    }

    // ---------- the other kinds of button ----------

    /// <summary>Changes a button (saving what is typed first).</summary>
    private void UpdateButton(string id, Action<DeckButton> change, bool rebuild = true)
    {
        Commit();
        DeckStore.UpdateButton(id, change);
        if (rebuild) Dispatcher.BeginInvoke(BuildEditor);
    }

    /// <summary>Sensible first settings for a kind (what the button had for the other kinds is kept, to switch back).</summary>
    private static void SetUpKind(DeckButton b, string kind)
    {
        var oldDefault = b.Label is "" or "New button" || ButtonKinds.All.Any(k => DefaultLabel(k.Kind, b) == b.Label);
        b.Kind = kind;
        switch (kind)
        {
            case ButtonKinds.Multi when b.Steps is null && b.Target.Trim().Length > 0:
                b.Steps = [new Step { Target = b.Target, Arguments = b.Arguments }];
                break;
            case ButtonKinds.Output when b.Outputs is null:
                b.Outputs = Task.Run(() => Audio.DefaultOutput()).Result is { } now ? [now] : [];
                break;
            case ButtonKinds.Power:
                b.Confirm = b.Power != "lock";
                break;
            case ButtonKinds.Display:
                b.Confirm = false;
                break;
        }
        if (oldDefault) b.Label = DefaultLabel(kind, b);
    }

    private static string DefaultLabel(string kind, DeckButton b) => kind switch
    {
        ButtonKinds.Multi => "Start",
        ButtonKinds.Keys => "Keys",
        ButtonKinds.Toggle => b.Toggle == "sound" ? "Mute" : "Mic",
        ButtonKinds.Volume => "Volume",
        ButtonKinds.Display => Displays.LabelOf(b.Display) is { Length: > 0 } d ? d : "Screens",
        ButtonKinds.Output => "Sound",
        ButtonKinds.Power => ButtonKinds.PowerActions.FirstOrDefault(p => p.Action == b.Power).Label ?? "Lock",
        ButtonKinds.Info => ButtonKinds.Tiles.FirstOrDefault(t => t.Tile == b.Tile).Label ?? "Clock",
        _ => "New button"
    };

    private void ChangeKind(string id, string kind) => UpdateButton(id, b => SetUpKind(b, kind));

    private void AddButtonOfKind(string kind)
    {
        var slot = _selected;
        var page = _page;
        DeckStore.Update(d =>
        {
            var b = new DeckButton { Page = page, Slot = slot, Label = "New button" };
            SetUpKind(b, kind);
            d.Buttons.Add(b);
        });
        BuildGrid();
        BuildEditor();
    }

    /// <summary>"Several steps": open things, press keys, wait (drop programs on the list), and the pause after each opened thing.</summary>
    private void BuildStepsEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Does, in this order"));
        var steps = button.Steps ?? [];
        var list = new StackPanel { AllowDrop = true, Background = Brushes.Transparent, MinHeight = 30 };
        list.DragOver += (_, e) => { e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; e.Handled = true; };
        list.Drop += (_, e) =>
        {
            e.Handled = true;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
                UpdateButton(button.Id, b => (b.Steps ??= []).AddRange(files.Select(f => new Step { Target = PackagedApps.AppsFolderLink(f) ?? f })));
        };

        void Change(int index, Action<Step> change, bool rebuild = false) =>
            UpdateButton(button.Id, b => { if (b.Steps is { } s && index < s.Count) change(s[index]); }, rebuild);

        for (var i = 0; i < steps.Count; i++)
        {
            var index = i;
            var step = steps[index];
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = new Button { Content = "✕", Padding = new Thickness(9, 4, 9, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this step" };
            AutomationName(remove, $"Remove step {index + 1}");
            remove.Click += (_, _) => UpdateButton(button.Id, b => { if (b.Steps is { } s && index < s.Count) s.RemoveAt(index); });
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            if (index > 0)
            {
                var up = new Button { Content = "↑", Padding = new Thickness(9, 4, 9, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Earlier" };
                AutomationName(up, $"Move step {index + 1} up");
                up.Click += (_, _) => UpdateButton(button.Id, b => { if (b.Steps is { } s && index < s.Count) (s[index - 1], s[index]) = (s[index], s[index - 1]); });
                DockPanel.SetDock(up, Dock.Right);
                row.Children.Add(up);
            }
            var number = new TextBlock { Text = $"{index + 1}.", Width = 20, VerticalAlignment = VerticalAlignment.Center, Foreground = R("Muted") };
            DockPanel.SetDock(number, Dock.Left);
            row.Children.Add(number);

            switch (step.Kind)
            {
                case "keys":
                {
                    var what = new TextBlock { Text = "Press", Width = 44, VerticalAlignment = VerticalAlignment.Center, Foreground = R("Muted") };
                    DockPanel.SetDock(what, Dock.Left);
                    row.Children.Add(what);
                    row.Children.Add(KeyBox(step.Keys, $"Step {index + 1} keys", combo => Change(index, s => s.Keys = combo)));
                    break;
                }
                case "wait":
                {
                    var what = new TextBlock { Text = "Wait", Width = 44, VerticalAlignment = VerticalAlignment.Center, Foreground = R("Muted") };
                    DockPanel.SetDock(what, Dock.Left);
                    row.Children.Add(what);
                    var waits = new[] { 0.5, 1, 2, 3, 5, 10, 15, 30, 60 };
                    var known = Array.IndexOf(waits, step.Seconds) >= 0 ? waits : [.. waits.Append(step.Seconds).Order()];
                    var wait = new ComboBox { ItemsSource = known.Select(Seconds).ToList(), SelectedIndex = Array.IndexOf(known, step.Seconds) };
                    AutomationName(wait, $"Step {index + 1} wait");
                    wait.SelectionChanged += (_, _) => { if (wait.SelectedIndex >= 0) Change(index, s => s.Seconds = known[wait.SelectedIndex]); };
                    row.Children.Add(wait);
                    break;
                }
                default:
                {
                    var box = new TextBox { Text = step.Target, ToolTip = step.Target };
                    AutomationName(box, $"Step {index + 1}");
                    box.LostKeyboardFocus += (_, _) =>
                    {
                        var text = PackagedApps.AppsFolderLink(box.Text.Trim()) ?? box.Text.Trim();
                        if (DeckStore.Find(button.Id)?.Steps is { } now && index < now.Count && now[index].Target != text)
                            Change(index, s => s.Target = text);
                    };
                    row.Children.Add(box);
                    break;
                }
            }
            list.Children.Add(row);
        }
        if (steps.Count == 0) list.Children.Add(Hint("Nothing yet: add programs, games, links, key presses and waits, or drop programs here from Explorer."));
        _editor.Children.Add(list);

        var adds = new WrapPanel { Margin = new Thickness(0, 4, 0, 0) };
        var addProgram = new Button { Content = "Add a program…", Margin = new Thickness(0, 0, 8, 8) };
        addProgram.Click += (_, _) =>
        {
            if (BrowseForTarget() is { } path) UpdateButton(button.Id, b => (b.Steps ??= []).Add(new Step { Target = PackagedApps.AppsFolderLink(path) ?? path }));
        };
        var addLink = new Button { Content = "Add a link", Margin = new Thickness(0, 0, 8, 8) };
        addLink.Click += (_, _) => UpdateButton(button.Id, b => (b.Steps ??= []).Add(new Step()));
        var addKeys = new Button { Content = "Add keys", Margin = new Thickness(0, 0, 8, 8) };
        addKeys.Click += (_, _) => UpdateButton(button.Id, b => (b.Steps ??= []).Add(new Step { Kind = "keys" }));
        var addWait = new Button { Content = "Add a wait", Margin = new Thickness(0, 0, 8, 8) };
        addWait.Click += (_, _) => UpdateButton(button.Id, b => (b.Steps ??= []).Add(new Step { Kind = "wait", Seconds = 2 }));
        adds.Children.Add(addProgram);
        adds.Children.Add(addLink);
        adds.Children.Add(addKeys);
        adds.Children.Add(addWait);
        _editor.Children.Add(adds);

        _editor.Children.Add(Caption("Pause after each thing it opens"));
        var delays = new[] { 0, 0.5, 1, 2, 3, 5, 10 };
        var delay = new ComboBox { ItemsSource = delays.Select(d => d == 0 ? "No pause" : Seconds(d)).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(delays, button.StepDelay)), HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140 };
        AutomationName(delay, "Pause between them");
        delay.SelectionChanged += (_, _) => { if (delay.SelectedIndex >= 0) UpdateButton(button.Id, b => b.StepDelay = delays[delay.SelectedIndex], rebuild: false); };
        _editor.Children.Add(delay);
        _editor.Children.Add(Hint("Apps that are already open are left as they are. Keys go to the app in front (after opening something, that is usually it). The picture is the first program's."));
    }

    private static string Seconds(double s) => s == 1 ? "1 second" : s == 60 ? "1 minute" : $"{s} seconds";

    /// <summary>Keys: the combination, and optionally an app to bring to the front first.</summary>
    private void BuildKeysEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Presses"));
        _editor.Children.Add(KeyBox(button.Keys, "Key combination", combo => UpdateButton(button.Id, b => b.Keys = combo, rebuild: false)));
        _editor.Children.Add(Hint("Click the box and press the keys, e.g. Ctrl+Shift+M or F13. TapDeck presses them on the PC, as if typed."));

        _editor.Children.Add(Caption("Bring this app to the front first (optional)"));
        var appBox = new TextBox { Text = button.App ?? "", ToolTip = "A part of the app's program name, e.g. obs64, Photoshop. Empty = the keys go to whatever is in front (global shortcuts)." };
        AutomationName(appBox, "Bring this app to the front first");
        appBox.LostKeyboardFocus += (_, _) =>
        {
            var text = appBox.Text.Trim();
            var value = text.Length == 0 ? null : text;
            if (value != DeckStore.Find(button.Id)?.App) UpdateButton(button.Id, b => b.App = value, rebuild: false);
        };
        _editor.Children.Add(appBox);
        _editor.Children.Add(Hint("For an app's own shortcuts: nothing is pressed when that app isn't open. Leave it empty for global shortcuts (Discord, OBS hotkeys, games)."));
    }

    /// <summary>Toggle: the PC's mic or sound, muted and unmuted by each tap (the phone shows it red while muted).</summary>
    private void BuildToggleEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Mutes and unmutes"));
        var choice = new ComboBox
        {
            ItemsSource = ButtonKinds.Toggles.Select(t => t.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(ButtonKinds.Toggles, t => t.Toggle == button.Toggle)),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 220
        };
        AutomationName(choice, "Mutes and unmutes");
        choice.SelectionChanged += (_, _) =>
        {
            if (choice.SelectedIndex < 0) return;
            var toggle = ButtonKinds.Toggles[choice.SelectedIndex].Toggle;
            UpdateButton(button.Id, b =>
            {
                var hadDefault = b.Label == DefaultLabel(ButtonKinds.Toggle, b);
                b.Toggle = toggle;
                if (hadDefault) b.Label = DefaultLabel(ButtonKinds.Toggle, b);
            });
        };
        _editor.Children.Add(choice);
        _editor.Children.Add(Hint("Each tap switches it. The key on the phone turns red while it is muted, so you can see it at a glance."));
    }

    /// <summary>Volume slider: the PC's or one app's.</summary>
    private void BuildVolumeEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("The volume of"));
        var whole = new RadioButton { Content = "The whole PC", IsChecked = string.IsNullOrWhiteSpace(button.App), Margin = new Thickness(0, 0, 0, 6) };
        var one = new RadioButton { Content = "One app", IsChecked = !string.IsNullOrWhiteSpace(button.App) };
        whole.Checked += (_, _) => UpdateButton(button.Id, b => b.App = null);
        one.Checked += (_, _) => UpdateButton(button.Id, b => b.App = string.IsNullOrWhiteSpace(b.App) ? "Spotify" : b.App);
        _editor.Children.Add(whole);
        _editor.Children.Add(one);
        if (!string.IsNullOrWhiteSpace(button.App))
        {
            var appBox = new TextBox { Text = button.App, Margin = new Thickness(0, 8, 0, 0), ToolTip = "A part of the app's program name, e.g. Spotify, chrome, Discord" };
            AutomationName(appBox, "Volume of app");
            appBox.LostKeyboardFocus += (_, _) =>
            {
                var text = appBox.Text.Trim();
                if (text.Length > 0 && text != DeckStore.Find(button.Id)?.App) UpdateButton(button.Id, b => b.App = text, rebuild: false);
            };
            _editor.Children.Add(appBox);
            _editor.Children.Add(Hint("Its program name as in Task Manager › Details, without .exe. It works while the app is making sound."));
        }
        _editor.Children.Add(Hint("On the phone: slide a finger up or down on the key to set the volume; tap it to mute or unmute."));
    }

    /// <summary>Screens: the Win+P setting a tap switches to.</summary>
    private void BuildDisplayEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Switches the screens to"));
        var modes = new ComboBox
        {
            ItemsSource = ButtonKinds.DisplayModes.Select(m => m.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(ButtonKinds.DisplayModes, m => m.Mode == button.Display)),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 180
        };
        AutomationName(modes, "Switches the screens to");
        modes.SelectionChanged += (_, _) =>
        {
            if (modes.SelectedIndex < 0) return;
            var mode = ButtonKinds.DisplayModes[modes.SelectedIndex].Mode;
            UpdateButton(button.Id, b =>
            {
                var hadDefault = b.Label == DefaultLabel(ButtonKinds.Display, b);
                b.Display = mode;
                if (hadDefault) b.Label = DefaultLabel(ButtonKinds.Display, b);
            });
        };
        _editor.Children.Add(modes);
        var confirm = new CheckBox { Content = "Ask for a second tap on the phone", IsChecked = button.Confirm, Margin = new Thickness(0, 10, 0, 0) };
        AutomationName(confirm, "Ask for a second tap");
        confirm.Checked += (_, _) => UpdateButton(button.Id, b => b.Confirm = true, rebuild: false);
        confirm.Unchecked += (_, _) => UpdateButton(button.Id, b => b.Confirm = false, rebuild: false);
        _editor.Children.Add(confirm);
        _editor.Children.Add(Hint("The same as Windows' Win+P. Make one key per setting (e.g. \"PC screen only\" and \"Second screen only\" for a TV). The key that matches the setting in use is lit on the phone."));
    }

    /// <summary>The key's colour and symbol on the phone.</summary>
    private void BuildLooksEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Colour on the phone"));
        // one line: the usual colour, the presets, then "your own" (a rainbow ring with + until one is chosen)
        var colours = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 0, 0, 6) };
        Border Swatch(string? hex, string name, bool chosen)
        {
            var swatch = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12), Cursor = Cursors.Hand, HorizontalAlignment = HorizontalAlignment.Center,
                Background = ColorWindow.Parse(hex) is { } c ? new SolidColorBrush(c) : R("Card"),
                BorderBrush = chosen ? R("Text") : R("Line"),
                BorderThickness = new Thickness(chosen ? 2.5 : 1),
                ToolTip = name
            };
            AutomationName(swatch, $"Colour {name}");
            colours.Children.Add(swatch);
            return swatch;
        }
        var isPreset = button.Color is null || ButtonKinds.Colors.Any(x => string.Equals(x.Hex, button.Color, StringComparison.OrdinalIgnoreCase));
        Swatch(null, "Usual", button.Color is null).MouseLeftButtonUp += (_, _) => UpdateButton(button.Id, b => b.Color = null);
        foreach (var (name, hex) in ButtonKinds.Colors)
            Swatch(hex, name, string.Equals(button.Color, hex, StringComparison.OrdinalIgnoreCase)).MouseLeftButtonUp += (_, _) => UpdateButton(button.Id, b => b.Color = hex);

        var own = Swatch(isPreset ? null : button.Color, isPreset ? "Your own colour…" : $"Your own colour ({button.Color}): click to change", !isPreset);
        if (isPreset)
        {
            var rainbow = new GradientStopCollection();
            for (var i = 0; i <= 6; i++) rainbow.Add(new GradientStop(ColorWindow.FromHsv(i * 60 % 360, 0.75, 1), i / 6.0));
            own.BorderBrush = new LinearGradientBrush(rainbow, 45);
            own.BorderThickness = new Thickness(2.5);
            own.Child = new TextBlock { Text = "+", FontSize = 15, Foreground = R("Text"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -2, 0, 0) };
        }
        own.MouseLeftButtonUp += (_, _) =>
        {
            var picker = new ColorWindow(this, button.Color);
            if (picker.ShowDialog() == true && picker.Chosen is { } hex) UpdateButton(button.Id, b => b.Color = hex);
        };
        _editor.Children.Add(colours);

        if (button.Kind == ButtonKinds.Info) return;
        _editor.Children.Add(Caption("Symbol"));
        var options = new List<(string? Symbol, string Label)> { (null, button.Kind is ButtonKinds.Open or ButtonKinds.Multi ? "Automatic (the program's icon)" : "Automatic") };
        options.AddRange(ButtonKinds.Symbols.Select(x => ((string?)x.Symbol, x.Label)));
        var symbols = new ComboBox
        {
            ItemsSource = options.Select(o =>
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new TextBlock { Text = ButtonKinds.Glyph(o.Symbol) ?? "", FontFamily = new FontFamily("Segoe MDL2 Assets"), Width = 24, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = o.Label });
                return row;
            }).ToList(),
            SelectedIndex = Math.Max(0, options.FindIndex(o => o.Symbol == button.Symbol)),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 220
        };
        AutomationName(symbols, "Symbol");
        symbols.SelectionChanged += (_, _) =>
        {
            if (symbols.SelectedIndex < 0) return;
            var symbol = options[symbols.SelectedIndex].Symbol;
            if (symbol != button.Symbol) UpdateButton(button.Id, b => b.Symbol = symbol);
        };
        _editor.Children.Add(symbols);
        if (button.IconFile is not null && button.Symbol is not null)
            _editor.Children.Add(Hint("The picture you chose is shown instead. Use the button above to go back to TapDeck's symbol."));
    }

    /// <summary>Sound output: which outputs a tap switches between.</summary>
    private void BuildOutputEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Switches between"));
        var (outputs, now) = Task.Run(() => (Audio.Outputs(), Audio.DefaultOutput())).Result;
        var chosen = button.Outputs ?? [];

        foreach (var output in outputs)
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = Audio.ShortName(output.Name) + (output.Id == now ? "   · playing now" : ""), TextWrapping = TextWrapping.Wrap },
                IsChecked = chosen.Contains(output.Id),
                Margin = new Thickness(0, 0, 0, 6)
            };
            AutomationName(box, Audio.ShortName(output.Name));
            box.Checked += (_, _) => UpdateButton(button.Id, b => { b.Outputs ??= []; if (!b.Outputs.Contains(output.Id)) b.Outputs.Add(output.Id); }, rebuild: false);
            box.Unchecked += (_, _) => UpdateButton(button.Id, b => b.Outputs?.Remove(output.Id), rebuild: false);
            _editor.Children.Add(box);
        }

        var missing = chosen.Count(id => outputs.All(o => o.Id != id));
        if (missing > 0)
        {
            var forget = new Button { Content = $"Forget {missing} output{(missing == 1 ? "" : "s")} that aren't connected", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
            forget.Click += (_, _) => UpdateButton(button.Id, b => b.Outputs?.RemoveAll(id => outputs.All(o => o.Id != id)));
            _editor.Children.Add(forget);
        }
        _editor.Children.Add(Hint(outputs.Count == 0
            ? "No sound output is connected to this PC right now."
            : "Each tap switches to the next output that is on (with only one on, a tap always goes back to it). The phone shows the one playing now. Chat apps keep their own device."));
    }

    /// <summary>Power: what it does, and whether the phone asks for a second tap.</summary>
    private void BuildPowerEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Action"));
        var offered = ButtonKinds.OfferedPowerActions(button.Power);
        var actions = new ComboBox
        {
            ItemsSource = offered.Select(p => p.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(offered, p => p.Action == button.Power)),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 160
        };
        AutomationName(actions, "Power action");
        actions.SelectionChanged += (_, _) =>
        {
            if (actions.SelectedIndex < 0) return;
            var action = offered[actions.SelectedIndex];
            UpdateButton(button.Id, b =>
            {
                var hadDefaultLabel = b.Label == DefaultLabel(ButtonKinds.Power, b);
                b.Power = action.Action;
                b.Confirm = action.Action != "lock";
                if (hadDefaultLabel) b.Label = action.Label;
            });
        };
        _editor.Children.Add(actions);

        var confirm = new CheckBox { Content = "Ask for a second tap on the phone (so it never happens by accident)", IsChecked = button.Confirm, Margin = new Thickness(0, 10, 0, 0) };
        AutomationName(confirm, "Ask for a second tap");
        confirm.Checked += (_, _) => UpdateButton(button.Id, b => b.Confirm = true, rebuild: false);
        confirm.Unchecked += (_, _) => UpdateButton(button.Id, b => b.Confirm = false, rebuild: false);
        _editor.Children.Add(confirm);
        _editor.Children.Add(Hint("Sleep needs the PC to support it; Wake PC on the phone can wake it again when Wake-on-LAN is on. Hibernate is listed only when it is turned on for this PC."));
    }

    /// <summary>Info tile: what it shows (it does nothing when tapped).</summary>
    private void BuildInfoEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Shows"));
        var tiles = new ComboBox
        {
            ItemsSource = ButtonKinds.Tiles.Select(t => t.Label).ToList(),
            SelectedIndex = Math.Max(0, Array.FindIndex(ButtonKinds.Tiles, t => t.Tile == button.Tile)),
            HorizontalAlignment = HorizontalAlignment.Left,
            MinWidth = 160
        };
        AutomationName(tiles, "Tile shows");
        tiles.SelectionChanged += (_, _) =>
        {
            if (tiles.SelectedIndex < 0) return;
            var tile = ButtonKinds.Tiles[tiles.SelectedIndex];
            UpdateButton(button.Id, b =>
            {
                if (b.Label == DefaultLabel(ButtonKinds.Info, b)) b.Label = tile.Label;
                b.Tile = tile.Tile;
            });
        };
        _editor.Children.Add(tiles);

        switch (button.Tile)
        {
            case "timer":
            {
                _editor.Children.Add(Caption("Runs for"));
                var minutes = new[] { 1, 2, 3, 5, 10, 15, 20, 25, 30, 45, 60, 90, 120 };
                var current = Math.Max(1, button.TimerSeconds / 60);
                var known = minutes.Contains(current) ? minutes : [.. minutes.Append(current).Order()];
                var length = new ComboBox
                {
                    ItemsSource = known.Select(m => m == 1 ? "1 minute" : m < 60 || m % 60 != 0 ? $"{m} minutes" : m == 60 ? "1 hour" : $"{m / 60} hours").ToList(),
                    SelectedIndex = Array.IndexOf(known, current),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    MinWidth = 140
                };
                AutomationName(length, "Timer runs for");
                length.SelectionChanged += (_, _) => { if (length.SelectedIndex >= 0) UpdateButton(button.Id, b => b.TimerSeconds = known[length.SelectedIndex] * 60, rebuild: false); };
                _editor.Children.Add(length);
                break;
            }
            case "disk":
            {
                _editor.Children.Add(Caption("Drive"));
                var drives = System.IO.DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
                                                         .Select(d => d.Name.TrimEnd('\\')).ToList();
                var system = IOPath.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
                var options = new List<string> { $"Windows' drive ({system})" };
                options.AddRange(drives);
                var drive = new ComboBox
                {
                    ItemsSource = options,
                    SelectedIndex = button.TileTarget.Length == 0 ? 0 : Math.Max(0, drives.FindIndex(d => d.Equals(button.TileTarget, StringComparison.OrdinalIgnoreCase)) + 1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    MinWidth = 180
                };
                AutomationName(drive, "Drive");
                drive.SelectionChanged += (_, _) =>
                {
                    if (drive.SelectedIndex >= 0) UpdateButton(button.Id, b => b.TileTarget = drive.SelectedIndex == 0 ? "" : drives[drive.SelectedIndex - 1], rebuild: false);
                };
                _editor.Children.Add(drive);
                break;
            }
            case "ping":
            {
                _editor.Children.Add(Caption("Address"));
                var host = new TextBox { Text = button.TileTarget, ToolTip = "Empty = 1.1.1.1 (Cloudflare). A game server or your router's address works too." };
                AutomationName(host, "Ping address");
                host.LostKeyboardFocus += (_, _) =>
                {
                    var text = host.Text.Trim();
                    if (text != DeckStore.Find(button.Id)?.TileTarget) UpdateButton(button.Id, b => b.TileTarget = text, rebuild: false);
                };
                _editor.Children.Add(host);
                break;
            }
        }

        _editor.Children.Add(Hint(button.Tile switch
        {
            "clock" => "The phone's own clock.",
            "timer" => "Counted on the phone: tap to start or pause, hold to reset. The phone vibrates and the key flashes when the time is up.",
            "stopwatch" => "Counted on the phone: tap to start or pause, hold to reset.",
            "network" => "Download (↓) and upload (↑) speed of the PC's internet connection, updated every two seconds while the phone shows the deck.",
            "ping" => "How long the address takes to answer, from the PC (empty = 1.1.1.1). Updated every two seconds while the phone shows the deck.",
            "battery" => "The PC's battery (⚡ = charging). PCs without a battery show \"No battery\".",
            _ => "Updated every two seconds while the phone shows the deck."
        }));
    }

    // ---------- the button's app (open or not, front, media and volume) ----------

    /// <summary>
    /// Which app the button stands for: the phone shows a dot while it is open, a tap then brings it to the front, and media and
    /// volume controls work on it. Found by itself for programs and shortcuts; for links and files the user names it.
    /// </summary>
    private void BuildAppEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Its app"));
        var found = LiveState.AppOf(new DeckButton { Target = button.Target, Label = button.Label });

        var appBox = new TextBox { Text = button.App ?? "", ToolTip = "A part of the app's program name, e.g. Spotify, chrome, dota2. Empty = found by itself." };
        AutomationName(appBox, "Its app");
        appBox.LostKeyboardFocus += (_, _) =>
        {
            var text = appBox.Text.Trim();
            var value = text.Length == 0 ? null : text;
            if (value != button.App)
            {
                DeckStore.UpdateButton(button.Id, b => b.App = value);
                Dispatcher.BeginInvoke(BuildEditor);
            }
        };
        _editor.Children.Add(appBox);

        var app = button.App is { Length: > 0 } named ? named : found;
        _editor.Children.Add(Hint(app is null
            ? "TapDeck can't tell which app this opens. Type its program name (as in Task Manager › Details, without .exe) to see on the phone when it is open."
            : button.App is null
                ? $"Found by itself: {app}. While it is open, the phone shows a green dot on the button."
                : $"While {app} is open, the phone shows a green dot on the button." + (found is not null && !found.Equals(app, StringComparison.OrdinalIgnoreCase) ? $" (Empty = {found}.)" : "")));

        if (app is not null)
        {
            var front = new CheckBox
            {
                Content = new TextBlock { Text = $"When {app} is already open, bring it to the front (instead of opening another)", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
                IsChecked = !button.OpenAnother,
                Margin = new Thickness(0, 8, 0, 0)
            };
            AutomationName(front, "Bring to the front when open");
            front.Checked += (_, _) => DeckStore.UpdateButton(button.Id, b => b.OpenAnother = false);
            front.Unchecked += (_, _) => DeckStore.UpdateButton(button.Id, b => b.OpenAnother = true);
            _editor.Children.Add(front);
        }
    }

    // ---------- pages ----------

    private static string PageName(Deck deck, DeckPage page) =>
        page.Name.Trim() is { Length: > 0 } name ? name : $"Page {deck.Pages.IndexOf(page) + 1}";

    /// <summary>The page names above the grid: click one to show it, drop a button on one to move it there, + adds a page.</summary>
    private void BuildTabs(Deck deck)
    {
        _tabs.Children.Clear();
        foreach (var page in deck.Pages)
        {
            var current = page.Id == _page;

            if (_renaming == page.Id)
            {
                var box = new TextBox { Text = PageName(deck, page), MaxLength = DeckPage.MaxName, MinWidth = 110, Margin = new Thickness(4, 0, 4, 6) };
                AutomationName(box, "Page name");
                var done = false;
                void Finish(bool keep)
                {
                    if (done) return;
                    done = true;
                    _renaming = null;
                    var name = box.Text.Trim();
                    if (keep && name.Length > 0 && name != page.Name)
                        DeckStore.Update(d => { if (d.Pages.FirstOrDefault(p => p.Id == page.Id) is { } p) p.Name = name; });
                    else Dispatcher.BeginInvoke(BuildGrid);
                }
                box.KeyDown += (_, e) =>
                {
                    if (e.Key is Key.Enter or Key.Escape) { e.Handled = true; Finish(e.Key == Key.Enter); }
                };
                box.LostKeyboardFocus += (_, _) => Finish(true);
                _tabs.Children.Add(box);
                Dispatcher.BeginInvoke(() => { box.Focus(); box.SelectAll(); }, DispatcherPriority.Input);
                continue;
            }

            var count = deck.Buttons.Count(b => b.Page == page.Id);
            var tab = new Button
            {
                Content = PageName(deck, page),
                Margin = new Thickness(4, 0, 4, 6),
                Padding = new Thickness(14, 5, 14, 6),
                AllowDrop = true,
                ToolTip = $"{count} button{(count == 1 ? "" : "s")}." + (page.Apps is { Count: > 0 } shownFor ? $" Shows by itself for {string.Join(", ", shownFor)}." : "") +
                          " Drop a button here to move it to this page. Right-click to rename, move or delete."
            };
            if (current) tab.Style = (Style)Application.Current.Resources["AccentButton"];
            AutomationName(tab, $"Page {PageName(deck, page)}");
            tab.Click += (_, _) => ShowPage(page.Id);
            tab.MouseDoubleClick += (_, _) => { _renaming = page.Id; BuildGrid(); };
            tab.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(SlotFormat) && !current ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            tab.Drop += (_, e) =>
            {
                e.Handled = true;
                if (current || e.Data.GetData(SlotFormat) is not int from) return;
                if (DeckStore.Snapshot().At(_page, from) is { } moved) MoveToPage(moved.Id, page.Id);
            };

            var menu = new ContextMenu();
            var rename = new MenuItem { Header = "Rename" };
            rename.Click += (_, _) => { _renaming = page.Id; BuildGrid(); };
            menu.Items.Add(rename);
            var forApps = new MenuItem { Header = "Show for apps…" };
            forApps.Click += (_, _) => { ShowPage(page.Id); Select(-1); BuildEditor(); };
            menu.Items.Add(forApps);
            var index = deck.Pages.IndexOf(page);
            if (index > 0)
            {
                var left = new MenuItem { Header = "Move left" };
                left.Click += (_, _) => MovePage(page.Id, -1);
                menu.Items.Add(left);
            }
            if (index < deck.Pages.Count - 1)
            {
                var right = new MenuItem { Header = "Move right" };
                right.Click += (_, _) => MovePage(page.Id, +1);
                menu.Items.Add(right);
            }
            if (deck.Pages.Count > 1)
            {
                var delete = new MenuItem { Header = new TextBlock { Text = "Delete page", Foreground = DeckUpdates.Theme.Brush("#FF8A8E") } };
                delete.Click += (_, _) => DeletePage(page.Id);
                menu.Items.Add(delete);
            }
            tab.ContextMenu = menu;
            _tabs.Children.Add(tab);
        }

        if (deck.Pages.Count < Deck.MaxPages)
        {
            var add = new Button { Content = "+", Margin = new Thickness(4, 0, 4, 6), Padding = new Thickness(12, 4, 12, 6), FontSize = 14, ToolTip = "Add a page" };
            AutomationName(add, "Add a page");
            add.Click += (_, _) => AddPage();
            _tabs.Children.Add(add);
        }
    }

    /// <summary>
    /// The page shown: the apps it shows by itself for. While one of them is in front on the PC, the phone goes to this page,
    /// and back to the page it was on when that app leaves the front.
    /// </summary>
    private void BuildPageSettings(Deck deck)
    {
        if (deck.Pages.FirstOrDefault(p => p.Id == _page) is not { } page) return;
        _editor.Children.Add(new Border { Height = 1, Background = R("Line"), Margin = new Thickness(0, 18, 0, 14) });
        _editor.Children.Add(new TextBlock { Text = $"Page \"{PageName(deck, page)}\"", FontSize = 15, FontWeight = FontWeights.SemiBold });
        _editor.Children.Add(Caption("Show it by itself while one of these apps is in front"));

        var apps = page.Apps ?? [];
        foreach (var app in apps)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var remove = new Button { Content = "✕", Padding = new Thickness(9, 4, 9, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove" };
            AutomationName(remove, $"Remove page app {app}");
            remove.Click += (_, _) => UpdatePage(page.Id, p => p.Apps?.Remove(app));
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = app, VerticalAlignment = VerticalAlignment.Center, FontSize = 13 });
            _editor.Children.Add(row);
        }

        var open = FrontApp.WithWindows().Where(n => !apps.Contains(n, StringComparer.OrdinalIgnoreCase)).ToList();
        var add = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
        var addButton = new Button { Content = "Add", Margin = new Thickness(8, 0, 0, 0) };
        AutomationName(addButton, "Add the chosen app");
        DockPanel.SetDock(addButton, Dock.Right);
        add.Children.Add(addButton);
        var choice = new ComboBox { IsEditable = false, ItemsSource = open, ToolTip = "Apps with a window open now" };
        AutomationName(choice, "App to add");
        add.Children.Add(choice);
        addButton.Click += (_, _) =>
        {
            if (choice.SelectedItem is string name) UpdatePage(page.Id, p => { p.Apps ??= []; if (!p.Apps.Contains(name, StringComparer.OrdinalIgnoreCase)) p.Apps.Add(name); });
        };
        _editor.Children.Add(add);

        var typed = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var typedButton = new Button { Content = "Add", Margin = new Thickness(8, 0, 0, 0) };
        AutomationName(typedButton, "Add the typed app");
        DockPanel.SetDock(typedButton, Dock.Right);
        typed.Children.Add(typedButton);
        var typedBox = new TextBox { ToolTip = "Or type a program name (as in Task Manager › Details, without .exe), e.g. Photoshop" };
        AutomationName(typedBox, "App name to add");
        typed.Children.Add(typedBox);
        typedButton.Click += (_, _) =>
        {
            var name = typedBox.Text.Trim();
            if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
            if (name.Length > 0) UpdatePage(page.Id, p => { p.Apps ??= []; if (!p.Apps.Contains(name, StringComparer.OrdinalIgnoreCase)) p.Apps.Add(name); });
        };
        _editor.Children.Add(typed);
        _editor.Children.Add(Hint(apps.Count == 0
            ? "Pick an open app or type its program name. The phone can turn this off (menu › Follow the app in front)."
            : "While one of these is in front, the phone shows this page, then goes back to the page it was on."));
    }

    private void UpdatePage(string id, Action<DeckPage> change)
    {
        DeckStore.Update(d => { if (d.Pages.FirstOrDefault(p => p.Id == id) is { } p) change(p); });
        BuildEditor();
    }

    private void ShowPage(string id)
    {
        if (id == _page) return;
        Commit();
        _page = id;
        _selected = -1;
        BuildGrid();
        BuildEditor();
    }

    private void AddPage()
    {
        Commit();
        var page = new DeckPage();
        DeckStore.Update(d =>
        {
            if (d.Pages.Count >= Deck.MaxPages) return;
            page.Name = $"Page {d.Pages.Count + 1}";
            d.Pages.Add(page);
        });
        _page = page.Id;
        _selected = -1;
        _renaming = page.Id;   // (named at once)
        BuildGrid();
        BuildEditor();
    }

    private void MovePage(string id, int by)
    {
        DeckStore.Update(d =>
        {
            var from = d.Pages.FindIndex(p => p.Id == id);
            var to = from + by;
            if (from < 0 || to < 0 || to >= d.Pages.Count) return;
            (d.Pages[from], d.Pages[to]) = (d.Pages[to], d.Pages[from]);
        });
    }

    private void DeletePage(string id)
    {
        var deck = DeckStore.Snapshot();
        if (deck.Pages.Count <= 1 || deck.Pages.FirstOrDefault(p => p.Id == id) is not { } page) return;
        var count = deck.Buttons.Count(b => b.Page == id);
        if (count > 0 && !AskWindow.Ask(this, $"Delete the page \"{PageName(deck, page)}\" and its {count} button{(count == 1 ? "" : "s")}?", "Delete", danger: true))
            return;

        _commitTimer.Stop();
        DeckStore.Update(d =>
        {
            foreach (var b in d.Buttons.Where(b => b.Page == id).ToList())
            {
                Icons.Forget(b.IconFile);
                d.Buttons.Remove(b);
            }
            d.Pages.RemoveAll(p => p.Id == id);
        });
        if (_page == id) _page = "";
        _selected = -1;
        _editingId = null;
        BuildGrid();
        BuildEditor();
    }

    /// <summary>Moves a button to the first empty slot of another page (and shows that page).</summary>
    private void MoveToPage(string buttonId, string pageId)
    {
        Commit();
        var moved = false;
        DeckStore.Update(d =>
        {
            if (d.Buttons.FirstOrDefault(b => b.Id == buttonId) is not { } b || d.FreeSlot(pageId) is not { } slot) return;
            b.Page = pageId;
            b.Slot = slot;
            moved = true;
        });

        var deck = DeckStore.Snapshot();
        if (!moved)
        {
            var name = deck.Pages.FirstOrDefault(p => p.Id == pageId) is { } p ? PageName(deck, p) : "That page";
            Toast($"{name} is full: make the grid bigger or free a slot there.", false);
            return;
        }

        _page = pageId;
        _selected = -1;
        BuildGrid();
        if (deck.Buttons.FirstOrDefault(b => b.Id == buttonId) is { } now) Select(now.Slot);
        else BuildEditor();
    }

    // ---------- extra controls (held down on the phone) ----------

    private void BuildControlsEditor(DeckButton button)
    {
        _editor.Children.Add(Caption("Extra controls  ·  hold the button on the phone"));
        var controls = button.Controls ?? [];

        // (above the list: an app like Photoshop can have dozens of controls)
        var buttons = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        if (Presets.CatalogFor(button) is { } catalog)
        {
            var choose = new Button { Content = $"Choose {catalog.Name} controls…", Style = (Style)Application.Current.Resources["AccentButton"], Margin = new Thickness(0, 0, 8, 8) };
            choose.Click += (_, _) => ChooseControls(button.Id, catalog);
            buttons.Children.Add(choose);
        }
        var add = new Button { Content = "Add a control ▾", Margin = new Thickness(0, 0, 8, 8) };
        var menu = new ContextMenu { PlacementTarget = add, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var choice in ControlKinds.All)
        {
            var item = new MenuItem { Header = choice.Menu };
            item.Click += (_, _) =>
            {
                UpdateControls(button.Id, list => list.Add(ControlKinds.Make(choice)), setApp: true);
                BuildEditor();
            };
            menu.Items.Add(item);
        }
        add.Click += (_, _) => menu.IsOpen = true;
        buttons.Children.Add(add);
        _editor.Children.Add(buttons);

        if (controls.Count == 0)
            _editor.Children.Add(Hint("None yet. Add play / pause, the app's volume, the microphone or any key combination."));

        foreach (var control in controls)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };

            var remove = new Button { Content = "✕", Padding = new Thickness(9, 4, 9, 5), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Remove this control", VerticalAlignment = VerticalAlignment.Top };
            AutomationName(remove, $"Remove control {control.Label}");
            remove.Click += (_, _) => { UpdateControls(button.Id, list => list.RemoveAll(c => c.Id == control.Id)); BuildEditor(); };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            var stack = new StackPanel();
            var line = new DockPanel();
            var label = new TextBox { Text = control.Label, MaxLength = 24, ToolTip = "The name on the phone" };
            AutomationName(label, $"Control label {control.Label}");
            label.LostKeyboardFocus += (_, _) =>
            {
                var text = label.Text.Trim();
                if (text.Length > 0 && text != control.Label) UpdateControls(button.Id, list => { if (list.Find(c => c.Id == control.Id) is { } c) c.Label = text; });
            };

            if (control.Kind == "keys")
            {
                var keys = KeyBox(control.Keys, $"Keys for {control.Label}",
                                  combo => UpdateControls(button.Id, list => { if (list.Find(c => c.Id == control.Id) is { } c) c.Keys = combo; }));
                keys.Width = 150;
                keys.Margin = new Thickness(6, 0, 0, 0);
                DockPanel.SetDock(keys, Dock.Right);
                line.Children.Add(keys);
            }

            line.Children.Add(label);
            stack.Children.Add(line);
            // what it does (a set key combination says it by itself)
            if (control.Kind != "keys" || control.Keys.Length == 0)
                stack.Children.Add(new TextBlock { Text = ControlKinds.Describe(control), FontSize = 11, Foreground = R("Muted"), Margin = new Thickness(2, 3, 0, 0) });

            // keys made by the user: optionally only pressed with the app in front (an app's own shortcuts need that)
            if (control.Kind == "keys" && control.Preset.Length == 0)
            {
                var front = new CheckBox
                {
                    Content = new TextBlock { Text = $"Bring {ControlRunner.AppOf(button)} to the front first", FontSize = 11 },
                    IsChecked = control.Focus,
                    Margin = new Thickness(2, 4, 0, 0),
                    ToolTip = "For the app's own shortcuts. Leave it off for global shortcuts (like Discord's keybinds)."
                };
                front.Checked += (_, _) => UpdateControls(button.Id, list => { if (list.Find(c => c.Id == control.Id) is { } c) c.Focus = true; });
                front.Unchecked += (_, _) => UpdateControls(button.Id, list => { if (list.Find(c => c.Id == control.Id) is { } c) c.Focus = false; });
                stack.Children.Add(front);
            }
            row.Children.Add(stack);
            _editor.Children.Add(row);
        }


        if (controls.Any(c => c.Kind == "keys"))
        {
            var discord = (button.Target + button.Label).Contains("discord", StringComparison.OrdinalIgnoreCase);
            _editor.Children.Add(Hint(discord
                ? $"TapDeck presses these keys on the PC. In Discord › Settings › Keybinds, add Toggle Mute = {Presets.DiscordMuteKeys} and Toggle Deafen = {Presets.DiscordDeafenKeys} (or record your own here)."
                : "TapDeck presses these keys on the PC, as if typed: the app's own shortcuts (global ones work even when it isn't in front)."));
        }
    }

    /// <summary>
    /// A box that takes a key combination: click it and press the keys (Backspace clears it). <paramref name="save"/> gets the
    /// combination as text ("Ctrl+Shift+M"; "" when cleared). Typed text never goes in.
    /// </summary>
    private static TextBox KeyBox(string keys, string name, Action<string> save)
    {
        var box = new TextBox
        {
            Text = KeyPress.Display(keys),
            IsReadOnlyCaretVisible = false,
            ToolTip = "Click here and press the key combination (Backspace clears it)"
        };
        AutomationName(box, name);
        box.PreviewKeyDown += (_, e) =>
        {
            var key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return;
            e.Handled = true;

            string? combo = key is Key.Back or Key.Delete && Keyboard.Modifiers == ModifierKeys.None ? "" : KeyPress.Format(Keyboard.Modifiers, key);
            if (combo is null) return;
            box.Text = KeyPress.Display(combo);
            save(combo);
        };
        box.PreviewTextInput += (_, e) => e.Handled = true;
        return box;
    }

    /// <summary>
    /// The app's control list with ticks: the ticked ones become the button's controls (in the app's order, keeping names the
    /// user changed), and the controls the user made themselves stay after them.
    /// </summary>
    private void ChooseControls(string buttonId, AppCatalog catalog)
    {
        Commit();
        if (DeckStore.Find(buttonId) is not { } button) return;

        var dialog = new ChooseControlsWindow(catalog, button.Controls ?? []) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Chosen is not { } chosen) return;

        DeckStore.UpdateButton(buttonId, b =>
        {
            var old = b.Controls ?? [];
            var own = old.Where(c => !catalog.Items.Any(i => i.Matches(c))).ToList();
            var picked = chosen.Select(item =>
            {
                var kept = old.FirstOrDefault(item.Matches);
                if (kept is null) return item.Make();
                kept.Preset = item.Key;
                kept.Focus = item.Focus;
                return kept;
            });
            b.Controls = [.. picked, .. own];
            b.App = catalog.App;
        });
        BuildEditor();
    }

    /// <summary>Changes a button's extra controls (a button that never had any gets an empty list first).</summary>
    private void UpdateControls(string buttonId, Action<List<ExtraControl>> change, bool setApp = false)
    {
        Commit();
        DeckStore.UpdateButton(buttonId, b =>
        {
            b.Controls ??= [];
            change(b.Controls);
            if (setApp && string.IsNullOrEmpty(b.App)) b.App = Presets.For(b)?.App ?? Presets.GuessApp(b);
        });
    }

    private void Changed()
    {
        _commitTimer.Stop();
        _commitTimer.Start();
    }

    /// <summary>Saves what is typed in the editor (half a second after the last key, or at once when something else happens).</summary>
    private void Commit()
    {
        _commitTimer.Stop();
        if (_editingId is not { } id || _labelBox is null) return;
        var current = DeckStore.Find(id);
        if (current is null) return;

        var label = _labelBox.Text.Trim();
        // (only "open" buttons have these boxes; the others keep what they had)
        var target = _targetBox?.Text.Trim() ?? current.Target;
        var args = _argsBox?.Text.Trim() ?? current.Arguments;

        // a Store app's .exe becomes its Start-menu link (Windows won't start the .exe itself)
        if (_targetBox is not null && PackagedApps.AppsFolderLink(target) is { } link)
        {
            target = link;
            _targetBox.Text = link;
            _commitTimer.Stop();
        }

        if (current.Label == label && current.Target == target && current.Arguments == args) return;

        DeckStore.UpdateButton(id, b =>
        {
            b.Label = label;
            b.Target = target;
            b.Arguments = args;
        });
    }

    private void UpdatePreview()
    {
        if (_preview is null || _editingId is null || DeckStore.Find(_editingId) is not { } button) return;
        _preview.Child = Picture(button, 64);
    }

    private void ExportDeck()
    {
        Commit();
        var dialog = new SaveFileDialog
        {
            Title = "Save the deck",
            Filter = $"TapDeck deck (*{DeckFile.Extension})|*{DeckFile.Extension}",
            FileName = $"TapDeck deck {DateTime.Now:yyyy-MM-dd}{DeckFile.Extension}"
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            DeckFile.Export(dialog.FileName);
            Toast($"Deck saved to {IOPath.GetFileName(dialog.FileName)}", true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Toast($"Couldn't save the deck: {ex.Message}", false);
        }
    }

    private void ImportDeck()
    {
        Commit();
        var dialog = new OpenFileDialog { Title = "Load a deck", Filter = $"TapDeck deck (*{DeckFile.Extension})|*{DeckFile.Extension}" };
        if (dialog.ShowDialog(this) != true) return;

        var deck = DeckStore.Snapshot();
        if (!AskWindow.Ask(this,
                $"Replace your deck ({deck.Buttons.Count} button{(deck.Buttons.Count == 1 ? "" : "s")} on {deck.Pages.Count} page{(deck.Pages.Count == 1 ? "" : "s")}) with the one in this file?\n\nYour deck now is kept as deck.backup-before-import.json.",
                "Replace"))
            return;

        try
        {
            var count = DeckFile.Import(dialog.FileName);
            _page = "";
            _selected = -1;
            _editingId = null;
            BuildGrid();
            BuildEditor();
            Toast($"Deck loaded: {count} button{(count == 1 ? "" : "s")}", true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Toast($"Couldn't load that deck: {ex.Message}", false);
        }
    }

    /// <summary>Replaces the deck with an earlier one (the deck now is kept, as for any loaded deck).</summary>
    private void RestoreBackup(Backups.Backup backup)
    {
        Commit();
        if (!AskWindow.Ask(this,
                $"Go back to the deck as it was on {backup.Time:dddd d MMMM, HH:mm}?\n\nYour deck now is kept as deck.backup-before-import.json.",
                "Go back"))
            return;
        try
        {
            var count = DeckFile.Import(backup.Path);
            _page = "";
            _selected = -1;
            _editingId = null;
            BuildGrid();
            BuildEditor();
            Toast($"Back to the deck from {backup.Time:d MMM, HH:mm}: {count} button{(count == 1 ? "" : "s")}", true);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            Toast($"Couldn't load that deck: {ex.Message}", false);
        }
    }

    private string? BrowseForTarget()
    {
        var dialog = new OpenFileDialog
        {
            Title = "What should this button open?",
            Filter = "Programs and shortcuts (*.exe;*.lnk;*.url;*.bat;*.cmd)|*.exe;*.lnk;*.url;*.bat;*.cmd|All files (*.*)|*.*",
            DereferenceLinks = false,
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu)
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void ChoosePicture(string id)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose a picture for this button",
            Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico)|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico"
        };
        if (dialog.ShowDialog(this) != true) return;

        string copied;
        try
        {
            copied = Icons.Import(dialog.FileName, id);
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
                                       or FileFormatException or System.Runtime.InteropServices.COMException)
        {
            AskWindow.Tell(this, "That picture couldn't be opened.");
            return;
        }

        Commit();
        DeckStore.UpdateButton(id, b =>
        {
            Icons.Forget(b.IconFile);
            b.IconFile = copied;
        });
        BuildEditor();
    }

    // ---------- phones ----------

    private void OnDevicesChanged() => Dispatcher.BeginInvoke(BuildPhones);

    private void BuildPhones()
    {
        _phones.Children.Clear();
        _phonesPages = string.Join("|", DeckStore.Snapshot().Pages.Select(p => p.Id + ":" + p.Name));
        _phones.Children.Add(Heading("Phones"));

        var devices = Devices.All();
        if (devices.Count == 0)
        {
            _phones.Children.Add(Hint("No phone is paired yet. Install TapDeck on your phone, then click \"Pair a phone\"."));
        }

        foreach (var device in devices)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var remove = new Button { Content = "Remove", Style = (Style)Application.Current.Resources["DangerButton"], Padding = new Thickness(10, 5, 10, 5), VerticalAlignment = VerticalAlignment.Center };
            AutomationName(remove, $"Remove {device.Name}");
            remove.Click += (_, _) =>
            {
                if (AskWindow.Ask(this, $"Remove {device.Name}? It will have to pair again to use the deck.", "Remove", danger: true))
                    Devices.Remove(device.Id);
            };
            DockPanel.SetDock(remove, Dock.Right);
            row.Children.Add(remove);

            // which pages this phone shows (a tablet can have its own pages): only offered with more than one page
            var deck = DeckStore.Snapshot();
            if (deck.Pages.Count > 1)
            {
                var shown = deck.Pages.Where(p => device.Shows(deck, p.Id)).ToList();
                var pagesButton = new Button
                {
                    Content = shown.Count == deck.Pages.Count ? "All pages ▾" : $"{shown.Count} page{(shown.Count == 1 ? "" : "s")} ▾",
                    Padding = new Thickness(10, 5, 10, 5), Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "The pages this phone shows"
                };
                AutomationName(pagesButton, $"Pages on {device.Name}");
                var pagesMenu = new ContextMenu { PlacementTarget = pagesButton, Placement = PlacementMode.Bottom };
                var all = new MenuItem { Header = "All pages", IsCheckable = true, IsChecked = shown.Count == deck.Pages.Count };
                all.Click += (_, _) => Devices.SetPages(device.Id, null);
                pagesMenu.Items.Add(all);
                pagesMenu.Items.Add(new Separator());
                foreach (var page in deck.Pages)
                {
                    var item = new MenuItem { Header = PageName(deck, page), IsCheckable = true, IsChecked = shown.Any(p => p.Id == page.Id) };
                    item.Click += (_, _) =>
                    {
                        var ticked = shown.Select(p => p.Id).ToList();
                        if (!ticked.Remove(page.Id)) ticked.Add(page.Id);
                        // (at least one page stays)
                        if (ticked.Count == 0) { Toast("A phone shows at least one page.", false); BuildPhones(); return; }
                        Devices.SetPages(device.Id, ticked.Count == deck.Pages.Count ? null : deck.Pages.Select(p => p.Id).Where(ticked.Contains).ToList());
                    };
                    pagesMenu.Items.Add(item);
                }
                pagesButton.Click += (_, _) => pagesMenu.IsOpen = true;
                DockPanel.SetDock(pagesButton, Dock.Right);
                row.Children.Add(pagesButton);
            }

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = device.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            var seen = device.LastSeenUtc is { } s ? $"last used {s.ToLocalTime():d MMM, HH:mm}" : "not used yet";
            text.Children.Add(new TextBlock { Text = $"paired {device.PairedUtc.ToLocalTime():d MMM yyyy}  ·  {seen}", FontSize = 12, Foreground = R("Muted") });
            row.Children.Add(text);
            _phones.Children.Add(row);
        }

        var pair = new Button { Content = "Pair a phone", Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        pair.Click += (_, _) => OpenPairing();
        _phones.Children.Add(pair);
    }

    public void OpenPairing()
    {
        if (_pairWindow is not null)
        {
            _pairWindow.Activate();
            return;
        }

        _pairWindow = new PairWindow { Owner = IsVisible ? this : null };
        _pairWindow.Closed += (_, _) => _pairWindow = null;
        _pairWindow.Show();
    }
}
