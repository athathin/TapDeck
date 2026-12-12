namespace TapDeck.Services;

/// <summary>Runs a button's extra controls and tells their state (what the phone's long-press panel shows).</summary>
internal static class ControlRunner
{
    public sealed record ControlView(string Id, string Label, string Icon, bool? Active, string Group);

    public sealed record MediaView(string Title, string Artist, string Album, bool Playing, string? Art);

    /// <summary>Running: the app is open (null = TapDeck can't tell which app it is); CanClose: it has a window to close.</summary>
    public sealed record Panel(string App, List<ControlView> Controls, MediaView? Media, int? Volume, bool? Running, bool CanClose);

    public static string AppOf(DeckButton button) =>
        button.App is { Length: > 0 } app ? app : Presets.GuessApp(button);

    /// <summary>Null when done, else why not (in words for the phone).</summary>
    public static async Task<string?> RunAsync(DeckButton button, ExtraControl control)
    {
        var app = AppOf(button);
        return control.Kind switch
        {
            "media" => await Media.RunAsync(app, control.Action),
            "volume" => await Task.Run(() => Audio.App(app, control.Action)),
            "mic" => await Task.Run(Audio.ToggleMic),
            "keys" when control.Focus => await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => WindowFocus.Bring(app) ?? KeyPress.Send(control.Keys)),
            "keys" => KeyPress.Send(control.Keys),
            _ => "This control isn't known to this TapDeck."
        };
    }

    public static async Task<Panel> PanelAsync(DeckButton button)
    {
        var app = AppOf(button);
        var controls = button.Controls ?? [];
        var hasMedia = controls.Any(c => c.Kind == "media");
        var hasVolume = controls.Any(c => c.Kind == "volume");

        Media.NowPlaying? now = null;
        if (hasMedia)
        {
            try { now = await Media.NowPlayingAsync(app); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Write(ex, "now playing"); }
        }

        var (appMuted, micMuted, level) = await Task.Run(() => (
            controls.Any(c => c.Kind == "volume" && c.Action == "mute") ? Audio.AppMuted(app) : null,
            controls.Any(c => c.Kind == "mic") ? Audio.MicMuted() : null,
            hasVolume ? Audio.AppLevel(app) : null));

        var views = controls.Select(c =>
        {
            var (icon, active) = (c.Kind, c.Action) switch
            {
                ("media", "play-pause") => (now?.Playing == true ? "pause" : "play", (bool?)null),
                ("volume", "mute") => (appMuted == true ? "volume-off" : "volume-on", appMuted),
                ("mic", _) => (micMuted == true ? "mic-off" : "mic", micMuted),
                _ => (c.Icon.Length > 0 ? c.Icon : ControlKinds.Find(c.Kind, c.Action).Icon, (bool?)null)
            };
            return new ControlView(c.Id, c.Label, icon, active, Presets.GroupOf(button, c));
        }).ToList();

        var media = now is null ? null : new MediaView(now.Title, now.Artist, now.Album, now.Playing, now.ArtKey);
        var watched = LiveState.AppOf(button);
        bool? running = null;
        var canClose = false;
        if (watched is not null)
        {
            running = await Task.Run(() => LiveState.IsRunning(watched));
            canClose = running == true && await Task.Run(() => WindowFocus.HasWindow(watched));
        }
        return new Panel(app, views, media, level, running, canClose);
    }
}
