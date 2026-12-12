namespace TapDeck.Services;

/// <summary>What a button does (<see cref="DeckButton.Kind"/>), and the words and pictures that go with each kind.</summary>
internal static class ButtonKinds
{
    public const string Open = "open";
    public const string Multi = "multi";
    public const string Keys = "keys";
    public const string Toggle = "toggle";
    public const string Volume = "volume";
    public const string Output = "output";
    public const string Display = "display";
    public const string Power = "power";
    public const string Info = "info";

    public static readonly (string Kind, string Label)[] All =
    [
        (Open, "Open a program, file or link"),
        (Multi, "Several steps (open, keys, wait)"),
        (Keys, "Press a key combination"),
        (Toggle, "Mute the mic or the sound"),
        (Volume, "Volume slider"),
        (Output, "Switch the sound output"),
        (Display, "Switch screens (extend, duplicate…)"),
        (Power, "Lock, sleep, restart or shut down"),
        (Info, "Show info (clock, CPU, timer…)"),
    ];

    public static string LabelOf(string kind) => All.FirstOrDefault(k => k.Kind == kind).Label ?? All[0].Label;

    /// <summary>
    /// The info tiles: what the PC sends as the tile's text. The clock, timer and stopwatch are the phone's own (they work while
    /// the PC is off).
    /// </summary>
    public static readonly (string Tile, string Label)[] Tiles =
    [
        ("clock", "Clock"),
        ("timer", "Timer"),
        ("stopwatch", "Stopwatch"),
        ("cpu", "CPU use"),
        ("memory", "Memory use"),
        ("gpu", "Graphics card use"),
        ("network", "Network use"),
        ("ping", "Internet ping"),
        ("disk", "Free disk space"),
        ("battery", "Battery"),
        ("uptime", "Time since start"),
        ("music", "Now playing"),
    ];

    /// <summary>The tiles the phone works out by itself (no live value from the PC).</summary>
    public static bool IsPhoneTile(string tile) => tile is "clock" or "timer" or "stopwatch";

    public static readonly (string Action, string Label, string Symbol)[] PowerActions =
    [
        ("lock", "Lock", "lock"),
        ("sleep", "Sleep", "sleep"),
        ("hibernate", "Hibernate", "hibernate"),
        ("restart", "Restart", "restart"),
        ("shutdown", "Shut down", "power"),
        ("signout", "Sign out", "logout"),
    ];

    public static readonly (string Toggle, string Label)[] Toggles =
    [
        ("mic", "The PC's microphone"),
        ("sound", "The PC's sound (all speakers)"),
    ];

    /// <summary>Windows' four ways of using a second screen (as Win+P offers them).</summary>
    public static readonly (string Mode, string Label)[] DisplayModes =
    [
        ("internal", "PC screen only"),
        ("clone", "Duplicate"),
        ("extend", "Extend"),
        ("external", "Second screen only"),
    ];

    /// <summary>The colours a key can have on the phone (null = the usual dark grey).</summary>
    public static readonly (string Name, string Hex)[] Colors =
    [
        ("Purple", "#7C5CFF"),
        ("Blue", "#2096F3"),
        ("Teal", "#14B8A6"),
        ("Green", "#3DD68C"),
        ("Yellow", "#F5C542"),
        ("Orange", "#FF8A3D"),
        ("Red", "#FF6B6B"),
        ("Pink", "#EC4899"),
        ("Grey", "#6B7280"),
    ];

    /// <summary>The symbols the user can give a key (drawn by the phone instead of the program's icon).</summary>
    public static readonly (string Symbol, string Label)[] Symbols =
    [
        ("star", "Star"), ("heart", "Heart"), ("home", "Home"), ("game", "Game"), ("music", "Music"), ("video", "Video"),
        ("mic", "Microphone"), ("camera", "Camera"), ("chat", "Chat"), ("mail", "Mail"), ("web", "Web"), ("folder", "Folder"),
        ("code", "Code"), ("terminal", "Terminal"), ("settings", "Settings"), ("bolt", "Lightning"), ("timer", "Timer"),
        ("sun", "Sun"), ("display", "Screen"), ("keyboard", "Keyboard"), ("volume", "Speaker"), ("lock", "Lock"),
    ];

    /// <summary>
    /// The power actions to offer in the editor: Hibernate only when this PC can hibernate right now (it is off on many PCs),
    /// plus <paramref name="current"/> so a button made earlier keeps showing what it does.
    /// </summary>
    public static (string Action, string Label, string Symbol)[] OfferedPowerActions(string? current) =>
        PowerActions.Where(p => p.Action != "hibernate" || p.Action == current || Services.Power.CanHibernate()).ToArray();

    /// <summary>
    /// The picture the phone draws for a button without one of its own (a power symbol, a speaker…, or the one the user chose);
    /// null for buttons that show their program's icon or their first letter.
    /// </summary>
    public static string? Symbol(DeckButton b, LiveState.Live? live)
    {
        if (b.Symbol is { Length: > 0 } chosen && Symbols.Any(s => s.Symbol == chosen)) return chosen;
        return b.Kind switch
        {
            Multi => "layers",
            Keys => "keyboard",
            Toggle when b.Toggle == "sound" => live?.Active == true ? "volume-off" : "volume",
            Toggle => live?.Active == true ? "mic-off" : "mic",
            Volume => live?.Active == true ? "volume-off" : "volume",
            Display => "display",
            Output => live?.Detail is { } name && (name.Contains("head", StringComparison.OrdinalIgnoreCase) || name.Contains("earphone", StringComparison.OrdinalIgnoreCase))
                ? "headphones" : "speaker",
            Power => PowerActions.FirstOrDefault(p => p.Action == b.Power).Symbol ?? "power",
            Info => b.Tile switch
            {
                "clock" => "clock",
                "music" => "music",
                "timer" => "timer",
                "stopwatch" => "stopwatch",
                "disk" => "disk",
                "battery" => "battery",
                "uptime" => "uptime",
                "ping" => "ping",
                _ => "gauge"
            },
            _ => null
        };
    }

    /// <summary>The same as a Segoe MDL2 Assets character, for the PC editor's tiles.</summary>
    public static string? Glyph(string? symbol) => symbol switch
    {
        "layers" => "",
        "headphones" => "",
        "speaker" => "",
        "lock" => "",
        "sleep" => "",
        "hibernate" => "",
        "restart" => "",
        "power" => "",
        "logout" => "",
        "clock" => "",
        "music" => "",
        "gauge" => "",
        "keyboard" => "",
        "mic" => "",
        "mic-off" => "",
        "volume" => "",
        "volume-off" => "",
        "display" => "",
        "timer" => "",
        "stopwatch" => "",
        "disk" => "",
        "battery" => "",
        "uptime" => "",
        "ping" => "",
        "star" => "",
        "heart" => "",
        "home" => "",
        "game" => "",
        "video" => "",
        "camera" => "",
        "chat" => "",
        "mail" => "",
        "web" => "",
        "folder" => "",
        "code" => "",
        "terminal" => "",
        "settings" => "",
        "bolt" => "",
        "sun" => "",
        _ => null
    };
}
