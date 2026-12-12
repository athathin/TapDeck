namespace TapDeck.Services;

/// <summary>The kinds of extra controls, with their names in the editor and the picture the phone shows for each.</summary>
internal static class ControlKinds
{
    public sealed record Choice(string Kind, string Action, string Label, string Icon, string Menu);

    /// <summary>What "Add a control" offers, in this order.</summary>
    public static readonly Choice[] All =
    [
        new("media", "play-pause", "Play / Pause", "play-pause", "Play / pause"),
        new("media", "next", "Next", "next", "Next track"),
        new("media", "previous", "Previous", "previous", "Previous track"),
        new("volume", "down", "Volume −", "volume-down", "App volume down"),
        new("volume", "up", "Volume +", "volume-up", "App volume up"),
        new("volume", "mute", "Sound off", "volume-off", "App sound on / off"),
        new("mic", "mute", "PC mic", "mic-off", "PC microphone on / off (Windows, all apps)"),
        new("keys", "", "Keys", "keys", "Key combination…"),
    ];

    public static ExtraControl Make(Choice c, string? label = null, string keys = "", string? icon = null) =>
        new() { Kind = c.Kind, Action = c.Action, Label = label ?? c.Label, Keys = keys, Icon = icon ?? c.Icon };

    public static Choice Find(string kind, string action) =>
        All.FirstOrDefault(c => c.Kind == kind && c.Action == action) ?? All[^1];

    /// <summary>A short description for the editor list.</summary>
    public static string Describe(ExtraControl c) =>
        c.Kind == "keys" ? (c.Keys.Length == 0 ? "Key combination: click the box and press the keys" : "Key combination") : Find(c.Kind, c.Action).Menu;
}

/// <summary>One control an app's list offers ("Brush", B). <see cref="Default"/> ones are added on their own.</summary>
internal sealed record CatalogItem(string Key, string Group, string Label, string Kind, string Action, string Keys, string Icon,
                                   bool Default, bool Focus)
{
    public ExtraControl Make() =>
        new() { Preset = Key, Kind = Kind, Action = Action, Label = Label, Keys = Keys, Icon = Icon, Focus = Focus };

    /// <summary>The control came from this item (by its id, or, for controls made before ids existed, by what it does).</summary>
    public bool Matches(ExtraControl c) =>
        c.Preset == Key || (c.Preset.Length == 0 && c.Kind == Kind && c.Action == Action && c.Keys == Keys);
}

/// <summary>The controls TapDeck knows for one app: its name, what its sound/media/windows go by, and the choices.</summary>
internal sealed record AppCatalog(string Name, string App, IReadOnlyList<CatalogItem> Items);

/// <summary>
/// The controls TapDeck offers for apps it recognizes (from the button's target and label). The default ones are filled in
/// for a new button (and once for older buttons that never had controls); "Choose controls…" in the editor picks any of them.
/// Keyboard shortcuts are the apps' own defaults (Windows).
/// </summary>
internal static class Presets
{
    /// <summary>Discord's global keybinds TapDeck presses (the user adds the same ones in Discord › Settings › Keybinds).</summary>
    public const string DiscordMuteKeys = "Ctrl+Alt+Shift+M";
    public const string DiscordDeafenKeys = "Ctrl+Alt+Shift+D";

    private static readonly string[] MusicApps =
        ["spotify", "tidal", "deezer", "applemusic", "apple music", "itunes", "vlc", "foobar", "musicbee", "aimp", "youtube music",
         "amazon music", "winamp", "zunemusic", "media player"];

    private static readonly (string Match, string App)[] Browsers =
        [("chrome", "Chrome"), ("msedge", "MSEdge"), ("edge", "MSEdge"), ("brave", "Brave"), ("opera", "Opera"), ("vivaldi", "Vivaldi")];

    public static AppCatalog? CatalogFor(DeckButton button)
    {
        var hay = (button.Target + " " + button.Label).ToLowerInvariant();

        if (hay.Contains("photoshop")) return Photoshop;
        if (hay.Contains("premiere")) return Premiere;
        if (hay.Contains("discord")) return Discord;

        var music = MusicApps.FirstOrDefault(hay.Contains);
        if (music is not null) return MediaCatalog(AppName(music));

        foreach (var (match, app) in Browsers)
            if (hay.Contains(match))
                return MediaCatalog(app);

        return null;
    }

    /// <summary>The app's default controls (for a new button), or null when TapDeck doesn't know the app.</summary>
    public static (string App, List<ExtraControl> Controls)? For(DeckButton button) =>
        CatalogFor(button) is { } catalog ? (catalog.App, catalog.Items.Where(i => i.Default).Select(i => i.Make()).ToList()) : null;

    /// <summary>The group a control is shown under on the phone ("Tools", "Edit"), or "" for none.</summary>
    public static string GroupOf(DeckButton button, ExtraControl control) =>
        CatalogFor(button)?.Items.FirstOrDefault(i => i.Matches(control))?.Group ?? "";

    // ---------- the apps ----------

    private static CatalogItem Item(string key, string group, string label, string keys, string icon, bool on = false) =>
        new(key, group, label, "keys", "", keys, icon, on, Focus: true);

    private static CatalogItem Media(string key, string group, string label, string kind, string action, string icon, bool on = true) =>
        new(key, group, label, kind, action, "", icon, on, Focus: false);

    private static AppCatalog MediaCatalog(string app) => new(app, app,
    [
        Media("media.previous", "Playback", "Previous", "media", "previous", "previous"),
        Media("media.playpause", "Playback", "Play / Pause", "media", "play-pause", "play-pause"),
        Media("media.next", "Playback", "Next", "media", "next", "next"),
        Media("volume.down", "Sound", "Volume −", "volume", "down", "volume-down"),
        Media("volume.mute", "Sound", "Sound off", "volume", "mute", "volume-off"),
        Media("volume.up", "Sound", "Volume +", "volume", "up", "volume-up"),
    ]);

    private static readonly AppCatalog Discord = new("Discord", "Discord",
    [
        new("discord.mute", "Discord", "Mute", "keys", "", DiscordMuteKeys, "mic-off", true, false),
        new("discord.deafen", "Discord", "Deafen", "keys", "", DiscordDeafenKeys, "headset-off", true, false),
        Media("pc.mic", "Windows", "PC mic", "mic", "mute", "mic-off"),
        Media("volume.mute", "Windows", "Sound", "volume", "mute", "volume-off"),
        Media("volume.down", "Windows", "Volume −", "volume", "down", "volume-down"),
        Media("volume.up", "Windows", "Volume +", "volume", "up", "volume-up"),
    ]);

    private static readonly AppCatalog Photoshop = new("Photoshop", "Photoshop",
    [
        Item("ps.move", "Tools", "Move", "V", "move", true),
        Item("ps.marquee", "Tools", "Marquee", "M", "select", true),
        Item("ps.lasso", "Tools", "Lasso", "L", "lasso", true),
        Item("ps.quickselect", "Tools", "Quick select", "W", "magic"),
        Item("ps.crop", "Tools", "Crop", "C", "crop", true),
        Item("ps.eyedropper", "Tools", "Eyedropper", "I", "eyedropper", true),
        Item("ps.healing", "Tools", "Healing", "J", "healing"),
        Item("ps.brush", "Tools", "Brush", "B", "brush", true),
        Item("ps.clone", "Tools", "Clone stamp", "S", "stamp"),
        Item("ps.eraser", "Tools", "Eraser", "E", "eraser", true),
        Item("ps.gradient", "Tools", "Gradient / Fill", "G", "fill"),
        Item("ps.dodge", "Tools", "Dodge / Burn", "O", "blur"),
        Item("ps.pen", "Tools", "Pen", "P", "pen"),
        Item("ps.type", "Tools", "Type", "T", "text", true),
        Item("ps.pathselect", "Tools", "Path select", "A", "pointer"),
        Item("ps.shape", "Tools", "Shape", "U", "shape"),
        Item("ps.hand", "Tools", "Hand", "H", "hand"),
        Item("ps.zoomtool", "Tools", "Zoom tool", "Z", "zoom-in"),
        Item("ps.smaller", "Brush", "Smaller", "OemOpenBrackets", "size-down", true),
        Item("ps.larger", "Brush", "Larger", "OemCloseBrackets", "size-up", true),
        Item("ps.defaultcolors", "Brush", "Black / white", "D", "palette"),
        Item("ps.swapcolors", "Brush", "Swap colours", "X", "swap"),
        Item("ps.quickmask", "Brush", "Quick mask", "Q", "mask"),
        Item("ps.undo", "Edit", "Undo", "Ctrl+Z", "undo", true),
        Item("ps.redo", "Edit", "Redo", "Ctrl+Shift+Z", "redo", true),
        Item("ps.transform", "Edit", "Transform", "Ctrl+T", "transform", true),
        Item("ps.deselect", "Edit", "Deselect", "Ctrl+D", "deselect", true),
        Item("ps.invert", "Edit", "Invert selection", "Ctrl+Shift+I", "invert"),
        Item("ps.copy", "Edit", "Copy", "Ctrl+C", "copy"),
        Item("ps.paste", "Edit", "Paste", "Ctrl+V", "paste"),
        Item("ps.newlayer", "Layers", "New layer", "Ctrl+Shift+N", "layer-add", true),
        Item("ps.duplicate", "Layers", "Duplicate layer", "Ctrl+J", "duplicate"),
        Item("ps.merge", "Layers", "Merge down", "Ctrl+E", "merge"),
        Item("ps.group", "Layers", "Group layers", "Ctrl+G", "folder"),
        Item("ps.fit", "View & file", "Fit on screen", "Ctrl+0", "fit"),
        Item("ps.actual", "View & file", "100 %", "Ctrl+1", "zoom-actual"),
        Item("ps.zoomin", "View & file", "Zoom in", "Ctrl+OemPlus", "zoom-in"),
        Item("ps.zoomout", "View & file", "Zoom out", "Ctrl+OemMinus", "zoom-out"),
        Item("ps.save", "View & file", "Save", "Ctrl+S", "save", true),
        Item("ps.export", "View & file", "Export as", "Ctrl+Alt+Shift+W", "export"),
    ]);

    private static readonly AppCatalog Premiere = new("Premiere Pro", "Adobe Premiere Pro",
    [
        Item("pr.selection", "Tools", "Selection", "V", "pointer", true),
        Item("pr.trackselect", "Tools", "Track select", "A", "track-select"),
        Item("pr.ripple", "Tools", "Ripple edit", "B", "ripple", true),
        Item("pr.razor", "Tools", "Razor", "C", "razor", true),
        Item("pr.slip", "Tools", "Slip", "Y", "slip"),
        Item("pr.pen", "Tools", "Pen", "P", "pen"),
        Item("pr.hand", "Tools", "Hand", "H", "hand", true),
        Item("pr.zoomtool", "Tools", "Zoom tool", "Z", "zoom-in"),
        Item("pr.type", "Tools", "Type", "T", "text"),
        Item("pr.play", "Playback", "Play / Stop", "Space", "play-pause", true),
        Item("pr.reverse", "Playback", "Reverse", "J", "rewind"),
        Item("pr.pause", "Playback", "Pause", "K", "pause"),
        Item("pr.forward", "Playback", "Forward", "L", "forward"),
        Item("pr.frameback", "Playback", "Frame back", "Left", "frame-back", true),
        Item("pr.framefwd", "Playback", "Frame forward", "Right", "frame-forward", true),
        Item("pr.goin", "Playback", "Go to in", "Shift+I", "go-in"),
        Item("pr.goout", "Playback", "Go to out", "Shift+O", "go-out"),
        Item("pr.markin", "Editing", "Mark in", "I", "mark-in", true),
        Item("pr.markout", "Editing", "Mark out", "O", "mark-out", true),
        Item("pr.addedit", "Editing", "Add edit", "Ctrl+K", "razor", true),
        Item("pr.trimprev", "Editing", "Ripple trim start", "Q", "trim-start", true),
        Item("pr.trimnext", "Editing", "Ripple trim end", "W", "trim-end", true),
        Item("pr.marker", "Editing", "Add marker", "M", "marker", true),
        Item("pr.matchframe", "Editing", "Match frame", "F", "match"),
        Item("pr.snap", "Editing", "Snap", "S", "snap"),
        Item("pr.undo", "Editing", "Undo", "Ctrl+Z", "undo", true),
        Item("pr.redo", "Editing", "Redo", "Ctrl+Shift+Z", "redo", true),
        Item("pr.zoomin", "Timeline & file", "Zoom in", "OemPlus", "zoom-in"),
        Item("pr.zoomout", "Timeline & file", "Zoom out", "OemMinus", "zoom-out"),
        Item("pr.zoomfit", "Timeline & file", "Zoom to sequence", "Oem5", "fit"),
        Item("pr.render", "Timeline & file", "Render in to out", "Enter", "render"),
        Item("pr.export", "Timeline & file", "Export media", "Ctrl+M", "export"),
        Item("pr.save", "Timeline & file", "Save", "Ctrl+S", "save", true),
    ]);

    /// <summary>The name the app's sound and media go by.</summary>
    private static string AppName(string recognized) => recognized switch
    {
        "spotify" => "Spotify",
        "apple music" or "applemusic" => "AppleMusic",
        "media player" or "zunemusic" => "ZuneMusic",
        "youtube music" => "YouTube Music",
        _ => System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(recognized)
    };

    /// <summary>A plain guess for any other program: its file name ("obs64.exe" → "obs64").</summary>
    public static string GuessApp(DeckButton button)
    {
        var target = button.Target.Trim().Trim('"');
        if (target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
        {
            var family = target[@"shell:AppsFolder\".Length..].Split('!')[0];
            var name = family.Split('_')[0];
            return name.Contains('.') ? name[(name.LastIndexOf('.') + 1)..] : name;
        }
        if (target.Contains("://")) return button.Label;
        return System.IO.Path.GetFileNameWithoutExtension(target) is { Length: > 0 } file ? file : button.Label;
    }
}
