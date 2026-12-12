using System.Globalization;
using System.IO;

namespace TapDeck.Services;

/// <summary>
/// Earlier decks, kept by themselves in %AppData%\TapDeck\backups: before a change, when the newest backup is more than ten
/// minutes old, the deck as it was is saved as a .tapdeck file (with its chosen pictures). The ten newest are kept; Deck ▾ ›
/// "Go back to an earlier deck" loads one.
/// </summary>
internal static class Backups
{
    public const int Keep = 10;
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(10);
    private const string Prefix = "deck-";
    private const string TimeFormat = "yyyyMMdd-HHmmss";

    public static string Folder => Paths.File("backups");

    public sealed record Backup(string Path, DateTime Time);

    /// <summary>The backups, newest first.</summary>
    public static List<Backup> All()
    {
        if (!Directory.Exists(Folder)) return [];
        var found = new List<Backup>();
        foreach (var file in Directory.GetFiles(Folder, Prefix + "*" + DeckFile.Extension))
        {
            var stamp = Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
            if (DateTime.TryParseExact(stamp, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                found.Add(new Backup(file, time));
        }
        return found.OrderByDescending(b => b.Time).ToList();
    }

    /// <summary>Called with the deck just before it changes (inside the deck's lock): saves it when a backup is due.</summary>
    public static void SaveIfDue(Deck deck)
    {
        if (deck.Buttons.Count == 0) return;
        try
        {
            var all = All();
            if (all.Count > 0 && DateTime.Now - all[0].Time < Every) return;

            Directory.CreateDirectory(Folder);
            DeckFile.Export(Path.Combine(Folder, Prefix + DateTime.Now.ToString(TimeFormat, CultureInfo.InvariantCulture) + DeckFile.Extension), deck.Copy());
            foreach (var old in All().Skip(Keep))
                File.Delete(old.Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            Log.Write(ex, "deck backup");
        }
    }
}
