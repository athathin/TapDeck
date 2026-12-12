using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace TapDeck.Services;

/// <summary>Opens what a button points to, as if the user double-clicked it in Explorer.</summary>
internal static class Launcher
{
    /// <summary>Null when it opened; otherwise what went wrong, in words for the phone.</summary>
    public static string? Launch(DeckButton button)
    {
        var target = Environment.ExpandEnvironmentVariables(button.Target.Trim().Trim('"'));
        if (target.Length == 0) return "This button doesn't open anything yet.";
        target = PackagedApps.AppsFolderLink(target) ?? target;

        var isLink = target.Contains("://", StringComparison.Ordinal) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase);
        if (!isLink && !File.Exists(target) && !Directory.Exists(target))
            return $"{Path.GetFileName(target)} isn't on the PC any more.";

        var start = new ProcessStartInfo(target) { UseShellExecute = true };
        if (!isLink)
        {
            if (button.Arguments.Trim().Length > 0) start.Arguments = button.Arguments.Trim();
            if (Path.GetDirectoryName(target) is { Length: > 0 } folder && Directory.Exists(folder)) start.WorkingDirectory = folder;
        }

        try
        {
            using var _ = Process.Start(start);
            return null;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return "It was cancelled on the PC.";
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 21 or 23 or 55 or 193 or 216 or 483 or 1117 or 1392)
        {
            // the program's file couldn't be read, or what was read isn't a program: a drive that fails or drops out makes
            // Windows say "not a valid application", which sends people looking in the wrong place
            var file = target.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? LiveState.ShortcutTarget(target) ?? target : target;
            var drive = Path.GetPathRoot(file)?.TrimEnd('\\');
            var where = string.IsNullOrEmpty(drive) ? "" : $" from drive {drive}";
            return ex.NativeErrorCode is 193 or 216
                ? $"Windows couldn't read {Path.GetFileName(file)}{where} as a program: the file is damaged or the drive failed to read it. Check that drive."
                : $"Windows couldn't read {Path.GetFileName(file)}{where}: the drive reported an error. Check that drive (cable, health).";
        }
        catch (Win32Exception ex)
        {
            return $"Windows couldn't open it: {ex.Message}";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
            return $"Windows couldn't open it: {ex.Message}";
        }
    }

}
