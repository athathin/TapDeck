using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace TapDeck.Services;

/// <summary>
/// What changes on the PC by itself and shows on the phone: which buttons' apps are open (a dot; a tap then brings the app to
/// the front), the sound output playing now, and the info tiles (CPU, memory, graphics card, now playing). Looked at every two
/// seconds, only while a phone is watching the deck; phones waiting for a change are told at once when something changed.
/// </summary>
internal static class LiveState
{
    private static readonly object Gate = new();
    private static HashSet<string> _running = new(StringComparer.OrdinalIgnoreCase);
    private static Dictionary<string, Live> _details = [];

    /// <summary>
    /// What a live button shows now: its text ("37%", "Speakers", the song…), whether it is on (a muted mic or sound), and a
    /// volume level 0–100.
    /// </summary>
    public sealed record Live(string Detail, bool? Active = null, int? Level = null);
    private static string? _autoPage;
    private static long _version = 1;
    private static TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static DateTime _watchedUtc = DateTime.MinValue;
    private static Task? _loop;
    private static readonly SemaphoreSlim Refreshing = new(1, 1);
    private static readonly Dictionary<string, string?> LinkTargets = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Goes up whenever something shown changed.</summary>
    public static long Version
    {
        get { lock (Gate) return _version; }
    }

    /// <summary>
    /// The app (part of a process name) a button stands for, or null when it can't be told: a program, a shortcut to one, a
    /// Store app, or the app the user named. Web links and documents only count when the user named the app.
    /// </summary>
    public static string? AppOf(DeckButton button)
    {
        if (button.Kind != ButtonKinds.Open) return null;
        if (button.App is { Length: > 0 } app) return app;

        var target = Environment.ExpandEnvironmentVariables(button.Target.Trim().Trim('"'));
        if (target.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase)) return Presets.GuessApp(button);
        if (target.Contains("://", StringComparison.Ordinal)) return null;

        if (target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) target = ShortcutTarget(target) ?? "";
        if (!target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;

        var name = Path.GetFileNameWithoutExtension(target);
        // (the shortcuts of many apps start an updater that starts the app: Discord's Update.exe, for one)
        return name.Equals("Update", StringComparison.OrdinalIgnoreCase) ? null : name;
    }

    /// <summary>The app is open now (by the last look; looks now when it wasn't seen).</summary>
    public static bool IsRunning(string app)
    {
        Watch();
        lock (Gate)
        {
            if (_running.Contains(app)) return true;
        }
        return Scan([app]).Count > 0;
    }

    /// <summary>The open apps, by the last look.</summary>
    public static HashSet<string> Running()
    {
        Watch();
        lock (Gate) return new HashSet<string>(_running, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The text each live button shows (button id → "37 %", "Speakers (Realtek Audio)", the song…), by the last look.</summary>
    public static Dictionary<string, Live> Details()
    {
        Watch();
        lock (Gate) return new Dictionary<string, Live>(_details);
    }

    /// <summary>The page that fits the app in front on the PC now (its id), or null when none does.</summary>
    public static string? AutoPage
    {
        get { lock (Gate) return _autoPage; }
    }

    /// <summary>Another app came to the front, or the pages changed: phones are told when another page fits now.</summary>
    public static void FrontChanged()
    {
        var page = FrontApp.PageFor(DeckStore.Snapshot(), FrontApp.Name);
        TaskCompletionSource done;
        lock (Gate)
        {
            if (page == _autoPage) return;
            _autoPage = page;
            _version++;
            done = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        done.TrySetResult();
    }

    /// <summary>Returns when something shown changed since <paramref name="version"/>, or after the timeout.</summary>
    public static async Task WaitForChangeAsync(long version, TimeSpan timeout, CancellationToken cancel)
    {
        Watch();
        Task changed;
        lock (Gate)
        {
            if (_version != version) return;
            changed = _changed.Task;
        }
        try { await changed.WaitAsync(timeout, cancel); }
        catch (TimeoutException) { }
    }

    /// <summary>Looks again now (after a button changed something: the sound output).</summary>
    public static Task RefreshNowAsync() => RefreshAsync();

    /// <summary>A phone is watching: keep looking for the next minute.</summary>
    private static void Watch()
    {
        bool wasIdle;
        lock (Gate)
        {
            wasIdle = DateTime.UtcNow - _watchedUtc > TimeSpan.FromSeconds(60);
            _watchedUtc = DateTime.UtcNow;
            if (_loop is { IsCompleted: false }) return;
            _loop = Task.Run(LoopAsync);
        }
        // (the first look after a quiet while is waited for, so the first answer is right)
        if (wasIdle)
        {
            try { RefreshAsync().Wait(TimeSpan.FromSeconds(3)); }
            catch (AggregateException ex) { Log.Write(ex, "live state"); }
        }
    }

    private static async Task LoopAsync()
    {
        while (true)
        {
            await Task.Delay(2000);
            lock (Gate)
            {
                if (DateTime.UtcNow - _watchedUtc > TimeSpan.FromSeconds(60)) return;
            }
            try { await RefreshAsync(); }
            catch (Exception ex) { Log.Write(ex, "live state"); }
        }
    }

    private static async Task RefreshAsync()
    {
        await Refreshing.WaitAsync();
        try
        {
            var deck = DeckStore.Snapshot();
            var apps = deck.Buttons.Select(AppOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var running = Scan(apps);
            var details = await DetailsOfAsync(deck);

            TaskCompletionSource done;
            lock (Gate)
            {
                if (running.SetEquals(_running) && details.Count == _details.Count && details.All(d => Equals(_details.GetValueOrDefault(d.Key), d.Value)))
                    return;
                _running = running;
                _details = details;
                _version++;
                done = _changed;
                _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            done.TrySetResult();
        }
        finally
        {
            Refreshing.Release();
        }
    }

    private static async Task<Dictionary<string, Live>> DetailsOfAsync(Deck deck)
    {
        var details = new Dictionary<string, Live>();
        var live = deck.Buttons.Where(b => b.Kind is ButtonKinds.Output or ButtonKinds.Toggle or ButtonKinds.Volume or ButtonKinds.Display
                                           || (b.Kind == ButtonKinds.Info && !ButtonKinds.IsPhoneTile(b.Tile))).ToList();
        if (live.Count == 0) return details;

        var tiles = live.Where(b => b.Kind == ButtonKinds.Info).Select(b => b.Tile).ToHashSet();
        // (CPU use is measured between two looks: the first look after a CPU tile appears shows "…")
        var cpu = tiles.Contains("cpu") ? SystemInfo.Cpu() : null;
        var memory = tiles.Contains("memory") ? SystemInfo.Memory() : null;
        var gpu = tiles.Contains("gpu") ? SystemInfo.Gpu() : null;
        var network = tiles.Contains("network") ? SystemInfo.Network() : null;
        var battery = tiles.Contains("battery") ? SystemInfo.Battery() : null;
        string? music = null;
        if (tiles.Contains("music"))
        {
            try { music = await Media.CurrentAsync(); }
            catch (Exception ex) when (ex is COMException or InvalidOperationException) { }
        }
        // (each address once, all at the same time)
        var pings = new Dictionary<string, Task<string?>>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in live.Where(b => b.Kind == ButtonKinds.Info && b.Tile == "ping"))
            if (!pings.ContainsKey(b.TileTarget)) pings[b.TileTarget] = SystemInfo.PingAsync(b.TileTarget);
        await Task.WhenAll(pings.Values);

        var output = live.Any(b => b.Kind == ButtonKinds.Output) ? await Task.Run(Audio.CurrentOutputName) : null;
        var needsSpeakers = live.Any(b => (b.Kind == ButtonKinds.Toggle && b.Toggle == "sound") || (b.Kind == ButtonKinds.Volume && string.IsNullOrWhiteSpace(b.App)));
        var speakers = needsSpeakers ? await Task.Run(Audio.Speakers) : null;
        var mic = live.Any(b => b.Kind == ButtonKinds.Toggle && b.Toggle == "mic") ? await Task.Run(Audio.MicMuted) : null;
        var display = live.Any(b => b.Kind == ButtonKinds.Display) ? Displays.Current() : null;

        static string Percent(int? value) => value is { } v ? $"{v}%" : "…";

        foreach (var b in live)
        {
            details[b.Id] = b.Kind switch
            {
                ButtonKinds.Output => new Live(output ?? "No sound output"),
                ButtonKinds.Toggle when b.Toggle == "sound" => speakers is { } sp ? new Live(sp.Muted ? "Muted" : "On", sp.Muted) : new Live("No sound output"),
                ButtonKinds.Toggle => mic is { } m ? new Live(m ? "Muted" : "On", m) : new Live("No microphone"),
                ButtonKinds.Volume => await VolumeOfAsync(b, speakers),
                // (the setting in use, when it is this button's: the phone shows it lit)
                ButtonKinds.Display => new Live(Displays.LabelOf(display), display is null ? null : display == b.Display),
                _ => new Live(b.Tile switch
                {
                    "cpu" => Percent(cpu),
                    "memory" => Percent(memory),
                    "gpu" => Percent(gpu),
                    // two lines: down, then up (the phone draws them one under the other)
                    "network" => network is { } n ? $"↓ {SystemInfo.Speed(n.Down)}\n↑ {SystemInfo.Speed(n.Up)}" : "…",
                    "music" => music ?? "Nothing playing",
                    "disk" => SystemInfo.Disk(b.TileTarget) ?? "No such drive",
                    "battery" => battery ?? "No battery",
                    "uptime" => SystemInfo.Uptime(),
                    "ping" => pings.GetValueOrDefault(b.TileTarget)?.Result ?? "No answer",
                    _ => ""
                })
            };
        }
        return details;
    }

    private static async Task<Live> VolumeOfAsync(DeckButton b, (int Level, bool Muted)? speakers)
    {
        if (string.IsNullOrWhiteSpace(b.App))
            return speakers is { } s ? new Live(s.Muted ? "Muted" : $"{s.Level}%", s.Muted, s.Level) : new Live("No sound output");

        var app = b.App.Trim();
        var (level, muted) = await Task.Run(() => (Audio.AppLevel(app), Audio.AppMuted(app)));
        return level is { } l ? new Live(muted == true ? "Muted" : $"{l}%", muted == true, l) : new Live("No sound");
    }

    /// <summary>Which of these apps have a process whose name contains them.</summary>
    private static HashSet<string> Scan(IReadOnlyCollection<string> apps)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (apps.Count == 0) return found;

        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                string name;
                try { name = process.ProcessName; }
                catch (InvalidOperationException) { continue; }
                foreach (var app in apps)
                    if (name.Contains(app, StringComparison.OrdinalIgnoreCase)) found.Add(app);
            }
        }
        return found;
    }

    /// <summary>What a .lnk shortcut points to (remembered), or null.</summary>
    public static string? ShortcutTarget(string lnk)
    {
        lock (LinkTargets)
            if (LinkTargets.TryGetValue(lnk, out var known)) return known;

        string? target = null;
        try
        {
            if (File.Exists(lnk))
            {
                var link = (IShellLinkW)new ShellLink();
                ((IPersistFile)link).Load(lnk, 0);
                var buffer = new StringBuilder(1024);
                link.GetPath(buffer, buffer.Capacity, IntPtr.Zero, 0);
                target = buffer.Length > 0 ? Environment.ExpandEnvironmentVariables(buffer.ToString()) : null;
                Marshal.ReleaseComObject(link);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or UnauthorizedAccessException or FileNotFoundException) { }

        lock (LinkTargets) LinkTargets[lnk] = target;
        return target;
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, int flags);
        // (the other methods aren't used; only the first one's place in the table matters)
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, int mode);
    }
}
