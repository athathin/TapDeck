using System.IO;
using System.Text.Json;

namespace TapDeck.Services;

/// <summary>One button of the deck: what it opens on the PC, and how it looks on the phone.</summary>
public sealed class DeckButton
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];

    /// <summary>What it does: <see cref="ButtonKinds"/> (open, multi, output, power, info).</summary>
    public string Kind { get; set; } = ButtonKinds.Open;

    /// <summary>multi: what it opens, in order (apps already open are left as they are).</summary>
    public List<Step>? Steps { get; set; }

    /// <summary>multi: seconds between two steps.</summary>
    public double StepDelay { get; set; } = 1;

    /// <summary>output: the sound outputs (Windows' device ids) a tap switches between.</summary>
    public List<string>? Outputs { get; set; }

    /// <summary>power: lock, sleep, restart, shutdown or signout.</summary>
    public string Power { get; set; } = "lock";

    /// <summary>The phone asks for a second tap before it is pressed (power buttons).</summary>
    public bool Confirm { get; set; }

    /// <summary>info: clock, cpu, memory, gpu, network, music, disk, battery, uptime, ping, timer or stopwatch.</summary>
    public string Tile { get; set; } = "clock";

    /// <summary>info "timer": how long it runs, in seconds (counted on the phone).</summary>
    public int TimerSeconds { get; set; } = 300;

    /// <summary>info "disk": the drive ("C:"); info "ping": the address asked. Empty = the usual (Windows' drive, 1.1.1.1).</summary>
    public string TileTarget { get; set; } = "";

    /// <summary>keys: the combination pressed ("Ctrl+Shift+M"); with <see cref="App"/> set, that app is brought to the front first.</summary>
    public string Keys { get; set; } = "";

    /// <summary>toggle: what it turns on and off (mic = the PC's microphone, sound = the PC's speakers).</summary>
    public string Toggle { get; set; } = "mic";

    /// <summary>display: internal (PC screen only), extend, clone (duplicate) or external (second screen only).</summary>
    public string Display { get; set; } = "extend";

    /// <summary>The key's colour on the phone ("#RRGGBB"), or null for the usual.</summary>
    public string? Color { get; set; }

    /// <summary>A symbol chosen for the key (<see cref="ButtonKinds.Symbols"/>): shown instead of the program's icon. Null = automatic.</summary>
    public string? Symbol { get; set; }

    /// <summary>The page it is on (<see cref="DeckPage.Id"/>).</summary>
    public string Page { get; set; } = "";

    /// <summary>Its place on the grid: row × columns + column.</summary>
    public int Slot { get; set; }

    /// <summary>
    /// When its app is already open: false = a tap brings it to the front (the usual), true = a tap starts another one (a new
    /// browser window, say).
    /// </summary>
    public bool OpenAnother { get; set; }

    public string Label { get; set; } = "";

    /// <summary>What it opens: a program, a shortcut (.lnk/.url), a file, or a link like steam://rungameid/570.</summary>
    public string Target { get; set; } = "";

    public string Arguments { get; set; } = "";

    /// <summary>A picture the user chose (copied into %AppData%\TapDeck\icons), or null for the program's own icon.</summary>
    public string? IconFile { get; set; }

    /// <summary>
    /// The extra controls shown when the button is held down on the phone (media, volume, keys, microphone). Null = never set:
    /// TapDeck fills in its suggestions for apps it knows (<see cref="Presets"/>); an empty list = the user removed them all.
    /// </summary>
    public List<ExtraControl>? Controls { get; set; }

    /// <summary>The app the media and volume controls work on: a part of its process name or media id ("Spotify").</summary>
    public string? App { get; set; }

    public DeckButton Copy()
    {
        var copy = (DeckButton)MemberwiseClone();
        copy.Controls = Controls?.Select(c => c.Copy()).ToList();
        copy.Steps = Steps?.Select(s => s.Copy()).ToList();
        copy.Outputs = Outputs?.ToList();
        return copy;
    }
}

/// <summary>One step of a "several things" button: open something, press keys, or wait.</summary>
public sealed class Step
{
    /// <summary>open (the usual), keys or wait.</summary>
    public string Kind { get; set; } = "open";
    public string Target { get; set; } = "";
    public string Arguments { get; set; } = "";

    /// <summary>keys: the combination pressed.</summary>
    public string Keys { get; set; } = "";

    /// <summary>wait: seconds.</summary>
    public double Seconds { get; set; } = 2;

    public bool IsOpen => Kind is not ("keys" or "wait");

    public Step Copy() => (Step)MemberwiseClone();

    /// <summary>A step that does something (an open step without a target, or keys without a combination, do nothing).</summary>
    public bool IsSet => Kind switch { "keys" => Keys.Length > 0, "wait" => Seconds > 0, _ => Target.Trim().Length > 0 };

    /// <summary>A plain button opening this step (to start it, find its app and its icon like any button's).</summary>
    public DeckButton AsButton() => new() { Target = Target, Arguments = Arguments, Label = System.IO.Path.GetFileNameWithoutExtension(Target) };
}

/// <summary>One extra control of a button (see <see cref="ControlKinds"/>).</summary>
public sealed class ExtraControl
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];

    /// <summary>media, volume, mic or keys.</summary>
    public string Kind { get; set; } = "";

    /// <summary>media: play-pause / next / previous; volume: up / down / mute; mic: mute; keys: (none).</summary>
    public string Action { get; set; } = "";

    public string Label { get; set; } = "";

    /// <summary>keys: the combination to press, like "Ctrl+Alt+Shift+M".</summary>
    public string Keys { get; set; } = "";

    /// <summary>The picture the phone shows (mic-off, headset-off, …); empty = the kind's own.</summary>
    public string Icon { get; set; } = "";

    /// <summary>The app list item it came from ("ps.brush"), or empty for one the user made.</summary>
    public string Preset { get; set; } = "";

    /// <summary>
    /// keys: bring the button's app to the front before pressing them (an app's own shortcuts only work there). When the app
    /// isn't open or can't be brought to the front, nothing is pressed.
    /// </summary>
    public bool Focus { get; set; }

    public ExtraControl Copy() => (ExtraControl)MemberwiseClone();
}

/// <summary>One page of the deck ("Games", "Work"): its own grid of buttons, the same size as the others.</summary>
public sealed class DeckPage
{
    public const int MaxName = 20;

    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";

    /// <summary>The page shows by itself on the phone while one of these apps is in front on the PC (parts of process names).</summary>
    public List<string>? Apps { get; set; }

    public DeckPage Copy()
    {
        var copy = (DeckPage)MemberwiseClone();
        copy.Apps = Apps?.ToList();
        return copy;
    }
}

public sealed class Deck
{
    public const int MinSize = 1;
    public const int MaxColumns = 8;
    public const int MaxRows = 8;
    public const int MaxPages = 12;

    public int Columns { get; set; } = 5;
    public int Rows { get; set; } = 3;

    /// <summary>Goes up by one at every saved change; the phone compares it to know when to reload.</summary>
    public long Revision { get; set; } = 1;

    /// <summary>The pages in their order (always at least one).</summary>
    public List<DeckPage> Pages { get; set; } = [];

    public List<DeckButton> Buttons { get; set; } = [];

    /// <summary>A button is shown only when its slot is inside the grid (shrinking the grid keeps the others, hidden).</summary>
    public bool IsVisible(DeckButton b) => b.Slot >= 0 && b.Slot / MaxColumns < Rows && b.Slot % MaxColumns < Columns;

    public DeckButton? At(string page, int slot) => Buttons.FirstOrDefault(b => b.Page == page && b.Slot == slot);

    /// <summary>The first empty slot inside the grid of a page (reading order), or null when it is full.</summary>
    public int? FreeSlot(string page)
    {
        for (var row = 0; row < Rows; row++)
            for (var column = 0; column < Columns; column++)
                if (At(page, row * MaxColumns + column) is null) return row * MaxColumns + column;
        return null;
    }

    /// <summary>Every button on a page that exists, and at least one page (decks from before pages get "Main").</summary>
    public bool Normalize()
    {
        var changed = false;
        Pages ??= [];
        if (Pages.Count == 0)
        {
            Pages.Add(new DeckPage { Id = "main", Name = "Main" });
            changed = true;
        }
        foreach (var b in Buttons)
            if (ButtonKinds.All.All(k => k.Kind != b.Kind))
            {
                b.Kind = ButtonKinds.Open;
                changed = true;
            }
        foreach (var b in Buttons)
            if (Pages.All(p => p.Id != b.Page))
            {
                b.Page = Pages[0].Id;
                changed = true;
            }
        return changed;
    }

    public Deck Copy() => new()
    {
        Columns = Columns, Rows = Rows, Revision = Revision,
        Pages = Pages.Select(p => p.Copy()).ToList(),
        Buttons = Buttons.Select(b => b.Copy()).ToList()
    };
}

/// <summary>
/// The deck, saved in %AppData%\TapDeck\deck.json. The window changes it; the server reads copies of it from its own threads,
/// and phones waiting for a change (<see cref="WaitForChangeAsync"/>) are told at once.
/// Slots are stored as row × <see cref="Deck.MaxColumns"/> + column, so changing the number of columns never moves a button.
/// </summary>
internal static class DeckStore
{
    private static readonly string FilePath = Paths.File("deck.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private static Deck? _deck;
    private static TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The deck changed (raised on the thread that changed it).</summary>
    public static event Action? Changed;

    /// <summary>A copy of the deck as it is now.</summary>
    public static Deck Snapshot()
    {
        lock (Gate)
            return Load().Copy();
    }

    /// <summary>Changes the deck, saves it, raises its revision, and wakes every phone waiting for a change.</summary>
    public static void Update(Action<Deck> change)
    {
        TaskCompletionSource done;
        lock (Gate)
        {
            var deck = Load();
            // (the deck as it was before this change, now and then: see Backups)
            Backups.SaveIfDue(deck);
            change(deck);
            deck.Normalize();
            FillPresets(deck);
            deck.Columns = Math.Clamp(deck.Columns, Deck.MinSize, Deck.MaxColumns);
            deck.Rows = Math.Clamp(deck.Rows, Deck.MinSize, Deck.MaxRows);
            deck.Revision++;
            Save();

            done = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        done.TrySetResult();
        Changed?.Invoke();
    }

    /// <summary>Lets every waiting phone's request finish now (a phone was removed: it must hear so at once).</summary>
    public static void WakeWaiters()
    {
        TaskCompletionSource done;
        lock (Gate)
        {
            done = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        done.TrySetResult();
    }

    /// <summary>Returns when the deck's revision is no longer <paramref name="revision"/>, or after <paramref name="timeout"/>.</summary>
    public static async Task WaitForChangeAsync(long revision, TimeSpan timeout, CancellationToken cancel)
    {
        Task changed;
        lock (Gate)
        {
            if (Load().Revision != revision) return;
            changed = _changed.Task;
        }

        try
        {
            await changed.WaitAsync(timeout, cancel);
        }
        catch (TimeoutException) { }
    }

    /// <summary>Changes one button (nothing happens when it was removed meanwhile).</summary>
    public static void UpdateButton(string id, Action<DeckButton> change) =>
        Update(d => { if (d.Buttons.FirstOrDefault(b => b.Id == id) is { } b) change(b); });

    public static string ToJson(Deck deck) => JsonSerializer.Serialize(deck, JsonOptions);

    public static Deck? FromJson(string text) => JsonSerializer.Deserialize<Deck>(text);

    public static DeckButton? Find(string id)
    {
        lock (Gate)
            return Load().Buttons.FirstOrDefault(b => b.Id == id) is { } b ? b.Copy() : null;
    }

    private static Deck Load()
    {
        if (_deck is not null) return _deck;
        try
        {
            _deck = File.Exists(FilePath) ? JsonSerializer.Deserialize<Deck>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // a damaged file is kept aside instead of being overwritten
            try { File.Copy(FilePath, FilePath + ".damaged", overwrite: true); } catch { }
            _deck = null;
        }

        _deck ??= new Deck();
        _deck.Buttons ??= [];

        // buttons made before Store apps were understood pointed at the app's .exe, which Windows won't start
        var fixedAny = _deck.Normalize();
        foreach (var b in _deck.Buttons)
            if (PackagedApps.AppsFolderLink(b.Target) is { } link)
            {
                b.Target = link;
                fixedAny = true;
            }
        if (FillPresets(_deck)) fixedAny = true;
        if (fixedAny) Save();

        return _deck;
    }

    /// <summary>
    /// Gives buttons that never had extra controls (null) TapDeck's suggestions for the app they open, when it knows it. A
    /// button stays "never set" while its app isn't recognized, so pointing it at Spotify later still brings the suggestions.
    /// </summary>
    private static bool FillPresets(Deck deck)
    {
        var changed = false;
        foreach (var b in deck.Buttons)
        {
            if (b.Kind != ButtonKinds.Open || b.Controls is not null || Presets.For(b) is not { } preset) continue;
            b.Controls = preset.Controls;
            b.App ??= preset.App;
            changed = true;
        }
        return changed;
    }

    private static void Save()
    {
        try { Paths.WriteAtomic(FilePath, JsonSerializer.Serialize(_deck, JsonOptions)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
