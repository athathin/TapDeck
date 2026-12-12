using System.IO;
using System.IO.Compression;
using System.Text.Json;

namespace TapDeck.Services;

/// <summary>
/// The whole deck in one file (a .tapdeck zip: deck.json and the pictures chosen for buttons), to keep as a backup or to take
/// to another PC. Importing replaces the deck; the one before is kept as deck.backup-before-import.json.
/// </summary>
internal static class DeckFile
{
    public const string Extension = ".tapdeck";
    private const long MaxPicture = 8 * 1024 * 1024;

    /// <summary>Saves the deck (by default the one now; a copy, as its pictures are renamed in it) to a .tapdeck file.</summary>
    public static void Export(string path, Deck? copy = null)
    {
        var deck = copy ?? DeckStore.Snapshot();
        var temp = path + ".tmp";
        using (var zip = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in deck.Buttons)
            {
                if (b.IconFile is not { } file || !File.Exists(file))
                {
                    b.IconFile = null;
                    continue;
                }
                var name = Path.GetFileName(file);
                if (used.Add(name)) zip.CreateEntryFromFile(file, "icons/" + name);
                b.IconFile = "icons/" + name;
            }

            using var writer = new StreamWriter(zip.CreateEntry("deck.json").Open());
            writer.Write(DeckStore.ToJson(deck));
        }
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Replaces the deck with the file's. Returns how many buttons it has; throws <see cref="InvalidDataException"/> for a bad file.</summary>
    public static int Import(string path)
    {
        Deck imported;
        var pictures = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.GetEntry("deck.json") ?? throw new InvalidDataException("This isn't a TapDeck file.");
            using (var reader = new StreamReader(entry.Open()))
                imported = DeckStore.FromJson(reader.ReadToEnd()) ?? throw new InvalidDataException("This TapDeck file is empty.");

            // only plain pictures in icons/ are taken (no paths elsewhere)
            foreach (var e in zip.Entries)
            {
                if (!e.FullName.StartsWith("icons/", StringComparison.Ordinal) || e.Length > MaxPicture) continue;
                var name = Path.GetFileName(e.FullName);
                if (name.Length == 0 || name != e.FullName["icons/".Length..]) continue;
                using var stream = e.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                pictures[name] = copy.ToArray();
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or NotSupportedException)
        {
            throw new InvalidDataException(ex is InvalidDataException ? ex.Message : "This file can't be read as a TapDeck deck.", ex);
        }

        imported.Buttons ??= [];
        imported.Pages ??= [];
        Directory.CreateDirectory(Paths.IconsFolder);
        foreach (var b in imported.Buttons)
        {
            if (b.IconFile is { } file && file.StartsWith("icons/", StringComparison.Ordinal) &&
                pictures.TryGetValue(file["icons/".Length..], out var bytes))
            {
                var target = Path.Combine(Paths.IconsFolder, $"{b.Id}-{DateTime.UtcNow.Ticks}{Path.GetExtension(file).ToLowerInvariant()}");
                File.WriteAllBytes(target, bytes);
                b.IconFile = target;
            }
            else b.IconFile = null;
        }

        try { File.Copy(Paths.File("deck.json"), Paths.File("deck.backup-before-import.json"), overwrite: true); }
        catch (IOException) { }

        DeckStore.Update(d =>
        {
            d.Columns = imported.Columns;
            d.Rows = imported.Rows;
            d.Pages = imported.Pages;
            d.Buttons = imported.Buttons;
        });
        return imported.Buttons.Count;
    }
}
