using System.IO;
using System.Security.Cryptography;
using System.Text;
using Windows.Media.Control;

namespace TapDeck.Services;

/// <summary>
/// Windows' media sessions (the ones the volume pop-up shows): play/pause, next and previous for one app, even when it isn't
/// in front, and what it is playing. An app is found by a part of its media id ("Spotify" matches
/// "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify" and "Spotify.exe").
/// </summary>
internal static class Media
{
    public sealed record NowPlaying(string Title, string Artist, string Album, bool Playing, string? ArtKey);

    private static GlobalSystemMediaTransportControlsSessionManager? _manager;
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly Dictionary<string, (string Key, byte[] Bytes)> Art = new(StringComparer.OrdinalIgnoreCase);

    private static async Task<GlobalSystemMediaTransportControlsSession?> SessionAsync(string app)
    {
        await Gate.WaitAsync();
        try
        {
            _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        }
        finally
        {
            Gate.Release();
        }

        return _manager.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId.Contains(app, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Null when done, else why not.</summary>
    public static async Task<string?> RunAsync(string app, string action)
    {
        var session = await SessionAsync(app);
        if (session is null) return $"{app} isn't playing anything right now.";

        var done = action switch
        {
            "play-pause" => await session.TryTogglePlayPauseAsync(),
            "next" => await session.TrySkipNextAsync(),
            "previous" => await session.TrySkipPreviousAsync(),
            _ => false
        };
        return done ? null : $"{app} didn't accept that.";
    }

    public static async Task<bool?> IsPlayingAsync(string app) =>
        await SessionAsync(app) is { } session
            ? session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
            : null;

    /// <summary>What the app is playing (with a key for its cover picture), or null when it has no media session.</summary>
    public static async Task<NowPlaying?> NowPlayingAsync(string app)
    {
        var session = await SessionAsync(app);
        if (session is null) return null;

        var props = await session.TryGetMediaPropertiesAsync();
        var playing = session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        if (props is null) return new NowPlaying("", "", "", playing, null);

        var songKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{app}|{props.Title}|{props.Artist}|{props.AlbumTitle}")))[..12].ToLowerInvariant();
        string? artKey = null;

        lock (Art)
            if (Art.TryGetValue(app, out var known) && known.Key == songKey) artKey = songKey;

        if (artKey is null && props.Thumbnail is { } thumbnail)
        {
            try
            {
                using var stream = (await thumbnail.OpenReadAsync()).AsStreamForRead();
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy);
                if (copy.Length is > 0 and < 4 * 1024 * 1024)
                {
                    lock (Art) Art[app] = (songKey, copy.ToArray());
                    artKey = songKey;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { }
        }

        return new NowPlaying(props.Title ?? "", props.Artist ?? "", props.AlbumTitle ?? "", playing, artKey);
    }

    /// <summary>What Windows shows as playing now (any app): "title · artist", or null when nothing plays.</summary>
    public static async Task<string?> CurrentAsync()
    {
        await Gate.WaitAsync();
        try { _manager ??= await GlobalSystemMediaTransportControlsSessionManager.RequestAsync(); }
        finally { Gate.Release(); }

        var session = _manager.GetCurrentSession();
        if (session is null) return null;
        var props = await session.TryGetMediaPropertiesAsync();
        if (props is null || string.IsNullOrWhiteSpace(props.Title)) return null;
        var paused = session.GetPlaybackInfo().PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        return (paused ? "⏸ " : "") + props.Title + (string.IsNullOrWhiteSpace(props.Artist) ? "" : "\n" + props.Artist);
    }

    /// <summary>The cover picture last read for the app (by its key), or null.</summary>
    public static byte[]? ArtFor(string app, string key)
    {
        lock (Art)
            return Art.TryGetValue(app, out var known) && known.Key == key ? known.Bytes : null;
    }
}
