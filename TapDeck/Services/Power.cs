using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// Lock, sleep, restart, shut down, sign out. Done a moment after answering, so the phone hears that it worked before the PC
/// goes. With the environment variable TAPDECK_POWER_TEST=1 nothing happens: the action is only written to power-test.log.
/// </summary>
internal static class Power
{
    /// <summary>Null when it will happen, else why not.</summary>
    public static string? Run(string action)
    {
        if (ButtonKinds.PowerActions.All(p => p.Action != action)) return "This TapDeck doesn't know that power action.";
        if (action == "hibernate" && !CanHibernate()) return "Hibernate is turned off on this PC.";

        if (Environment.GetEnvironmentVariable("TAPDECK_POWER_TEST") == "1")
        {
            try { File.AppendAllText(Paths.File("power-test.log"), $"{DateTime.Now:HH:mm:ss} {action}{Environment.NewLine}"); } catch { }
            return null;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(800);
            try
            {
                switch (action)
                {
                    case "lock": LockWorkStation(); break;
                    case "sleep": SetSuspendState(false, false, false); break;
                    case "hibernate": SetSuspendState(true, false, false); break;
                    case "restart": Shutdown("/r /t 0"); break;
                    case "shutdown": Shutdown("/s /t 0"); break;
                    case "signout": ExitWindowsEx(0, 0); break;
                }
            }
            catch (Exception ex) { Log.Write(ex, $"power {action}"); }
        });
        return null;
    }

    /// <summary>
    /// Whether this PC can hibernate now: the firmware supports S4 and hibernation is on (hiberfil.sys exists; "powercfg /h off"
    /// removes it).
    /// </summary>
    public static bool CanHibernate()
    {
        try
        {
            // SYSTEM_POWER_CAPABILITIES starts with BOOLEANs (1 byte each): PowerButtonPresent, SleepButtonPresent, LidPresent,
            // SystemS1, SystemS2, SystemS3, SystemS4 (6), SystemS5, HiberFilePresent (8), …
            var caps = new byte[256];
            return GetPwrCapabilities(caps) && caps[6] != 0 && caps[8] != 0;
        }
        catch (Exception ex)
        {
            Log.Write(ex, "power capabilities");
            return false;
        }
    }

    private static void Shutdown(string arguments)
    {
        using var _ = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    [DllImport("user32.dll")] private static extern bool LockWorkStation();
    [DllImport("user32.dll")] private static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("powrprof.dll")] private static extern bool GetPwrCapabilities([Out] byte[] capabilities);
    [DllImport("powrprof.dll")] private static extern bool SetSuspendState(bool hibernate, bool force, bool disableWakeEvents);
}
