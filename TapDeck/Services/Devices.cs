using System.IO;
using System.Text.Json;

namespace TapDeck.Services;

/// <summary>
/// The phones allowed to use the deck, saved in %AppData%\TapDeck\devices.json. Only a hash of each phone's secret is kept.
/// Used from the server's threads and the window: every access is locked.
/// </summary>
internal static class Devices
{
    public const int MaxDevices = 20;

    public sealed class Device
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string TokenHash { get; set; } = "";
        public DateTime PairedUtc { get; set; }
        public DateTime? LastSeenUtc { get; set; }

        /// <summary>The pages this phone shows (their ids, in the deck's order); null = all of them.</summary>
        public List<string>? Pages { get; set; }

        /// <summary>Whether this phone shows the page (pages deleted since don't count: none left = all).</summary>
        public bool Shows(Deck deck, string page) =>
            Pages is null || !deck.Pages.Any(p => Pages.Contains(p.Id)) || Pages.Contains(page);
    }

    private static readonly string FilePath = Paths.File("devices.json");
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly object Gate = new();
    private static List<Device>? _devices;

    /// <summary>A phone was added, removed or used. Raised on any thread.</summary>
    public static event Action? Changed;

    public static List<Device> All()
    {
        lock (Gate)
            return Load().OrderByDescending(d => d.PairedUtc)
                         .Select(d => new Device { Id = d.Id, Name = d.Name, PairedUtc = d.PairedUtc, LastSeenUtc = d.LastSeenUtc, Pages = d.Pages?.ToList() })
                         .ToList();
    }

    /// <summary>Adds a phone and returns its secret (given to it once). The least used one goes when the list is full.</summary>
    public static string Add(string name)
    {
        var token = Protocol.NewToken();
        lock (Gate)
        {
            var devices = Load();
            while (devices.Count >= MaxDevices)
                devices.Remove(devices.MinBy(d => d.LastSeenUtc ?? d.PairedUtc)!);

            devices.Add(new Device
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Name = name,
                TokenHash = Protocol.HashToken(token),
                PairedUtc = DateTime.UtcNow
            });
            Save();
        }

        Changed?.Invoke();
        return token;
    }

    /// <summary>The phone this secret belongs to (and notes it was used), or null.</summary>
    public static Device? Find(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        var hash = Protocol.HashToken(token);
        Device? found;
        var noteUse = false;

        lock (Gate)
        {
            found = Load().FirstOrDefault(d => Protocol.SameSecret(d.TokenHash, hash));
            if (found is null) return null;

            if (found.LastSeenUtc is not { } seen || DateTime.UtcNow - seen > TimeSpan.FromMinutes(5))
            {
                found.LastSeenUtc = DateTime.UtcNow;
                Save();
                noteUse = true;
            }
        }

        if (noteUse) Changed?.Invoke();
        return found;
    }

    /// <summary>Chooses the pages a phone shows (null = all); its deck is sent again at once.</summary>
    public static void SetPages(string id, List<string>? pages)
    {
        lock (Gate)
        {
            if (Load().FirstOrDefault(d => d.Id == id) is not { } device) return;
            device.Pages = pages;
            Save();
        }
        // (a new revision, so the phone takes the new answer)
        DeckStore.Update(_ => { });
        Changed?.Invoke();
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            if (Load().RemoveAll(d => d.Id == id) == 0) return;
            Save();
        }

        DeckStore.WakeWaiters();
        Changed?.Invoke();
    }

    private static List<Device> Load()
    {
        if (_devices is not null) return _devices;
        try
        {
            _devices = File.Exists(FilePath) ? DeckUpdates.SafeFile.Load(FilePath, f => JsonSerializer.Deserialize<List<Device>>(File.ReadAllText(f))) : null;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _devices = null;
        }
        return _devices ??= [];
    }

    private static void Save()
    {
        try { Paths.WriteAtomic(FilePath, JsonSerializer.Serialize(_devices, JsonOptions)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
