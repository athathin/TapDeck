using System.Windows.Threading;

namespace TapDeck.Services;

/// <summary>
/// Doing what a button does, for any kind: from a phone (<see cref="Server"/>) and from "Try it on this PC" (the editor).
/// Shell calls (starting programs, bringing windows to the front) run on the UI thread through <paramref name="ui"/>.
/// </summary>
internal static class ButtonActions
{
    /// <summary>What happened: Error (null when it worked), Done (in words, for the PC's message), Focused (an open app was brought to the front).</summary>
    public sealed record Result(string? Error, string Done, bool Focused = false);

    public static string Shown(string label) => string.IsNullOrWhiteSpace(label) ? "a button" : label;

    public static async Task<Result> PressAsync(DeckButton button, Dispatcher ui) => button.Kind switch
    {
        ButtonKinds.Multi => await StepsAsync(button, ui),
        ButtonKinds.Keys => await KeysAsync(button, ui),
        ButtonKinds.Toggle => await ToggleAsync(button),
        ButtonKinds.Volume => await MuteAsync(button),
        ButtonKinds.Display => await DisplayAsync(button),
        ButtonKinds.Output => await OutputAsync(button),
        ButtonKinds.Power => Power(button),
        ButtonKinds.Info => new Result("This is an info tile: it only shows.", ""),
        _ => await OpenAsync(button, ui)
    };

    /// <summary>Opens it, or brings its app to the front when that is open already (unless the button opens another each time).</summary>
    private static async Task<Result> OpenAsync(DeckButton button, Dispatcher ui)
    {
        var app = button.OpenAnother ? null : LiveState.AppOf(button);
        return await ui.InvokeAsync(() =>
        {
            var focus = app is not null && WindowFocus.HasWindow(app);
            var error = focus ? WindowFocus.Bring(app!) : Launcher.Launch(button);
            return new Result(error, focus ? $"Brought {Shown(button.Label)} to the front" : $"Opened {Shown(button.Label)}", focus);
        });
    }

    /// <summary>
    /// Each step in turn: open (one that is already open is left as it is), press keys, or wait. The button's pause comes after
    /// each thing opened (when more steps follow).
    /// </summary>
    private static async Task<Result> StepsAsync(DeckButton button, Dispatcher ui)
    {
        var steps = (button.Steps ?? []).Where(s => s.IsSet).ToList();
        if (steps.Count == 0) return new Result("This button doesn't do anything yet.", "");

        string? firstProblem = null;
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            switch (step.Kind)
            {
                case "wait":
                    await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(step.Seconds, 0, 60)));
                    break;
                case "keys":
                    if (KeyPress.Send(step.Keys) is { } keysProblem) firstProblem ??= $"{KeyPress.Display(step.Keys)}: {keysProblem}";
                    break;
                default:
                    var open = step.AsButton();
                    if (LiveState.AppOf(open) is { } app && await Task.Run(() => LiveState.IsRunning(app))) continue;
                    var problem = await ui.InvokeAsync(() => Launcher.Launch(open));
                    if (problem is not null) firstProblem ??= $"{MainWindow.NiceName(open.Target)}: {problem}";
                    if (i < steps.Count - 1) await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(button.StepDelay, 0, 30)));
                    break;
            }
        }
        return new Result(firstProblem, $"Did {Shown(button.Label)} ({steps.Count} steps)");
    }

    /// <summary>Presses the key combination (bringing the button's app to the front first, when it names one).</summary>
    private static async Task<Result> KeysAsync(DeckButton button, Dispatcher ui)
    {
        var app = button.App?.Trim();
        var error = string.IsNullOrEmpty(app)
            ? KeyPress.Send(button.Keys)
            : await ui.InvokeAsync(() => WindowFocus.Bring(app) ?? KeyPress.Send(button.Keys));
        return new Result(error, $"Pressed {KeyPress.Display(button.Keys)}");
    }

    private static async Task<Result> ToggleAsync(DeckButton button)
    {
        var sound = button.Toggle == "sound";
        var error = await Task.Run(() => sound ? Audio.ToggleSpeakers() : Audio.ToggleMic());
        await LiveState.RefreshNowAsync();
        var muted = await Task.Run(() => sound ? Audio.Speakers()?.Muted : Audio.MicMuted());
        return new Result(error, $"{(sound ? "Sound" : "Microphone")} {(muted == true ? "muted" : "on")}");
    }

    /// <summary>A tap on a volume slider mutes or unmutes (its app's sound, or the PC's).</summary>
    private static async Task<Result> MuteAsync(DeckButton button)
    {
        var app = button.App?.Trim();
        var error = await Task.Run(() => string.IsNullOrEmpty(app) ? Audio.ToggleSpeakers() : Audio.App(app, "mute"));
        await LiveState.RefreshNowAsync();
        return new Result(error, $"{Shown(button.Label)}: mute switched");
    }

    /// <summary>Sets the volume of a slider (0–100), from the phone's drag.</summary>
    public static async Task<Result> SetLevelAsync(DeckButton button, int level)
    {
        if (button.Kind != ButtonKinds.Volume) return new Result("This button isn't a volume slider.", "");
        var app = button.App?.Trim();
        var error = await Task.Run(() => string.IsNullOrEmpty(app) ? Audio.SetSpeakers(level) : Audio.SetAppLevel(app, level));
        await LiveState.RefreshNowAsync();
        return new Result(error, $"{Shown(button.Label)}: {level}%");
    }

    private static async Task<Result> DisplayAsync(DeckButton button)
    {
        var error = await Task.Run(() => Displays.Switch(button.Display));
        await LiveState.RefreshNowAsync();
        return new Result(error, $"Screens: {Displays.LabelOf(button.Display)}");
    }

    private static async Task<Result> OutputAsync(DeckButton button)
    {
        var error = await Task.Run(() => Audio.NextOutput(button.Outputs ?? []));
        await LiveState.RefreshNowAsync();
        var now = await Task.Run(Audio.CurrentOutputName);
        return new Result(error, $"Sound now on {now ?? "the next output"}");
    }

    private static Result Power(DeckButton button)
    {
        var label = ButtonKinds.PowerActions.FirstOrDefault(p => p.Action == button.Power).Label ?? button.Power;
        return new Result(Services.Power.Run(button.Power), label);
    }
}
