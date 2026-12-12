using System.IO;
using System.Runtime.InteropServices;

namespace TapDeck.Services;

/// <summary>
/// How the PC uses its screens, as Win+P switches it: PC screen only, duplicate, extend, second screen only. With the
/// environment variable TAPDECK_DISPLAY_TEST=1 Windows is only asked whether it could (nothing changes), and the answer is
/// written to display-test.log.
/// </summary>
internal static class Displays
{
    private const uint TopologyInternal = 0x1, TopologyClone = 0x2, TopologyExtend = 0x4, TopologyExternal = 0x8;
    private const uint Validate = 0x40, Apply = 0x80;
    private const uint QdcDatabaseCurrent = 0x4;

    private static uint? Topology(string mode) => mode switch
    {
        "internal" => TopologyInternal,
        "clone" => TopologyClone,
        "extend" => TopologyExtend,
        "external" => TopologyExternal,
        _ => null
    };

    /// <summary>Null when done, else why not.</summary>
    public static string? Switch(string mode)
    {
        if (Topology(mode) is not { } topology) return "This TapDeck doesn't know that screen setting.";
        var test = Environment.GetEnvironmentVariable("TAPDECK_DISPLAY_TEST") == "1";

        var result = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, topology | (test ? Validate : Apply));
        if (test)
        {
            try { File.AppendAllText(Paths.File("display-test.log"), $"{DateTime.Now:HH:mm:ss} {mode} {result}{Environment.NewLine}"); } catch { }
        }
        return result == 0 ? null
             : mode is "internal" ? "Windows couldn't switch to the PC screen only (does this PC have its own screen?)."
             : "Windows couldn't switch the screens. Is a second screen connected?";
    }

    /// <summary>The setting in use now ("extend"…), or null when Windows doesn't say (a single screen, say).</summary>
    public static string? Current()
    {
        try
        {
            if (GetDisplayConfigBufferSizes(QdcDatabaseCurrent, out var paths, out var modes) != 0) return null;
            var pathBuffer = Marshal.AllocHGlobal((int)Math.Max(1, paths) * 72);
            var modeBuffer = Marshal.AllocHGlobal((int)Math.Max(1, modes) * 64);
            try
            {
                if (QueryDisplayConfig(QdcDatabaseCurrent, ref paths, pathBuffer, ref modes, modeBuffer, out var topology) != 0) return null;
                return topology switch
                {
                    TopologyInternal => "internal",
                    TopologyClone => "clone",
                    TopologyExtend => "extend",
                    TopologyExternal => "external",
                    _ => null
                };
            }
            finally
            {
                Marshal.FreeHGlobal(pathBuffer);
                Marshal.FreeHGlobal(modeBuffer);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public static string LabelOf(string? mode) => ButtonKinds.DisplayModes.FirstOrDefault(m => m.Mode == mode).Label ?? "";

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(uint numPaths, IntPtr paths, uint numModes, IntPtr modes, uint flags);

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPaths, out uint numModes);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint numPaths, IntPtr paths, ref uint numModes, IntPtr modes, out uint topology);
}
