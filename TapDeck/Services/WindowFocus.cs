using System.Diagnostics;
using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// Brings an app's window to the front (an app's own shortcuts, like Photoshop's B for Brush, only reach it there). Call on
/// the UI thread. Keys are only pressed when this worked, so they never land in some other window.
/// </summary>
internal static class WindowFocus
{
    /// <summary>Null when the app's window is in front now, else why not.</summary>
    public static string? Bring(string app)
    {
        var window = FindWindow(app);
        if (window == IntPtr.Zero) return $"{app} isn't open on the PC.";
        if (IsInFront(window)) return null;

        if (IsIconic(window)) ShowWindow(window, 9);   // SW_RESTORE

        // Windows only lets the app in front hand the front to another window: TapDeck borrows the right by sharing the
        // front window's input for a moment
        var front = GetForegroundWindow();
        var frontThread = GetWindowThreadProcessId(front, out _);
        var ownThread = GetCurrentThreadId();
        var attached = frontThread != 0 && frontThread != ownThread && AttachThreadInput(ownThread, frontThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (attached) AttachThreadInput(ownThread, frontThread, false);
        }

        for (var i = 0; i < 20 && !IsInFront(window); i++) Thread.Sleep(25);
        return IsInFront(window) ? null : $"Couldn't bring {app} to the front, so nothing was pressed.";
    }

    /// <summary>The app has a window that can be brought to the front (not only an icon in the tray).</summary>
    public static bool HasWindow(string app) => FindWindow(app) != IntPtr.Zero;

    /// <summary>
    /// Asks the app's windows to close, as their ✕ does (the app may still ask to save). Null when it was asked, else why not.
    /// </summary>
    public static string? Close(string app)
    {
        var asked = 0;
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!process.ProcessName.Contains(app, StringComparison.OrdinalIgnoreCase)) continue;
                    var handle = process.MainWindowHandle;
                    if (handle == IntPtr.Zero || !IsWindowVisible(handle)) continue;
                    if (PostMessage(handle, 0x0010, IntPtr.Zero, IntPtr.Zero)) asked++;   // WM_CLOSE
                }
                catch (InvalidOperationException) { }
            }
        }
        return asked > 0 ? null : $"{app} has no window open on the PC.";
    }

    /// <summary>The app's main window: the visible main window of the first process whose name contains <paramref name="app"/>.</summary>
    private static IntPtr FindWindow(string app)
    {
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try
                {
                    if (!process.ProcessName.Contains(app, StringComparison.OrdinalIgnoreCase)) continue;
                    var handle = process.MainWindowHandle;
                    if (handle != IntPtr.Zero && IsWindowVisible(handle)) return handle;
                }
                catch (InvalidOperationException) { }
            }
        }
        return IntPtr.Zero;
    }

    /// <summary>The window in front belongs to the same process (a dialog or panel of the app counts).</summary>
    private static bool IsInFront(IntPtr window)
    {
        var front = GetForegroundWindow();
        if (front == window) return true;
        GetWindowThreadProcessId(front, out var frontPid);
        GetWindowThreadProcessId(window, out var pid);
        return frontPid != 0 && frontPid == pid;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool on);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
}
