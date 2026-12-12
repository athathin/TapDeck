using System.IO;

namespace TapDeck.Services;

/// <summary>Errors worth keeping, in %AppData%\TapDeck\error.log (kept small).</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(Exception ex, string where)
    {
        try
        {
            lock (Gate)
            {
                var path = Paths.File("error.log");
                Directory.CreateDirectory(Paths.DataFolder);
                if (File.Exists(path) && new FileInfo(path).Length > 512 * 1024) File.Delete(path);
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {where}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
