using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// The app in front on the PC (its process name), for pages that show by themselves while their app is in front. Windows tells
/// TapDeck each time another window comes to the front (no polling). Start on the UI thread: the hook needs its message loop.
/// </summary>
internal static class FrontApp
{
    private static WinEventProc? _proc;   // (kept alive: Windows calls it)
    private static IntPtr _hook;
    private static volatile string? _name;

    /// <summary>The process name of the window in front (null until known, or when it can't be read).</summary>
    public static string? Name => _name;

    /// <summary>Raised when another app comes to the front (on the UI thread).</summary>
    public static event Action? Changed;

    public static void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = (_, _, window, _, _, _, _) => Set(window);
        _hook = SetWinEventHook(EventSystemForeground, EventSystemForeground, IntPtr.Zero, _proc, 0, 0, WinEventOutOfContext);
        Set(GetForegroundWindow());
    }

    public static void Stop()
    {
        if (_hook != IntPtr.Zero) UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    /// <summary>The first page (in the deck's order) that shows by itself for this app, or null.</summary>
    public static string? PageFor(Deck deck, string? app)
    {
        if (string.IsNullOrEmpty(app)) return null;
        return deck.Pages.FirstOrDefault(p => p.Apps?.Any(a => a.Trim().Length > 0 && app.Contains(a.Trim(), StringComparison.OrdinalIgnoreCase)) == true)?.Id;
    }

    /// <summary>The apps with a window open now (their process names), to choose from in the editor.</summary>
    public static List<string> WithWindows()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var own = Environment.ProcessId;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (process.Id != own && process.MainWindowHandle != IntPtr.Zero && process.MainWindowTitle.Length > 0)
                        names.Add(process.ProcessName);
                }
                catch (InvalidOperationException) { }
            }
        }
        return [.. names];
    }

    private static void Set(IntPtr window)
    {
        string? name = null;
        uint pid = 0;
        if (window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 && pid != 0)
        {
            try
            {
                using var process = Process.GetProcessById((int)pid);
                name = process.ProcessName;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { }
        }
        // (TapDeck's own window doesn't count: setting pages up shouldn't change the phone)
        if (name is null || pid == Environment.ProcessId || name == _name) return;
        _name = name;
        Changed?.Invoke();
    }

    private const uint EventSystemForeground = 3;
    private const uint WinEventOutOfContext = 0;

    private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr window, int objectId, int childId, uint thread, uint time);

    [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
