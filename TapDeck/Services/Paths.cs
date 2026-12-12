using System.IO;
using System.Text;

namespace TapDeck.Services;

/// <summary>Where TapDeck keeps its files (%AppData%\TapDeck), and saving a file without ever leaving half of it behind.</summary>
internal static class Paths
{
    /// <summary>%AppData%\TapDeck; TAPDECK_DATA points it elsewhere (tests, so they never touch the real deck).</summary>
    public static readonly string DataFolder = Environment.GetEnvironmentVariable("TAPDECK_DATA") is { Length: > 0 } other
        ? other
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TapDeck");

    public static string File(string name) => Path.Combine(DataFolder, name);

    public static string IconsFolder => Path.Combine(DataFolder, "icons");

    /// <summary>Writes to a temporary file first and then swaps it in, so a crash mid-way never leaves a broken file.</summary>
    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        System.IO.File.WriteAllText(temp, text, new UTF8Encoding(false));
        if (System.IO.File.Exists(path))
            System.IO.File.Replace(temp, path, null, ignoreMetadataErrors: true);
        else
            System.IO.File.Move(temp, path);
    }
}
