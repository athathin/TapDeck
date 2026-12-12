using System.IO;
using System.Xml;

namespace TapDeck.Services;

/// <summary>
/// Microsoft Store apps (Spotify, WhatsApp, Xbox, …) live in C:\Program Files\WindowsApps, where Windows refuses to start their
/// .exe directly ("Access is denied"), and the folder's name carries the version, so it changes with every update. They are
/// started by their app id instead, as the Start menu does: shell:AppsFolder\&lt;package family&gt;!&lt;app id&gt;.
/// </summary>
internal static class PackagedApps
{
    /// <summary>The Start-menu link for a file inside a Store app's folder, or null when the path isn't one.</summary>
    public static string? AppsFolderLink(string path)
    {
        try
        {
            var full = Path.GetFullPath(Environment.ExpandEnvironmentVariables(path.Trim().Trim('"')));
            const string marker = @"\WindowsApps\";
            var at = full.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (at < 0) return null;

            var rest = full[(at + marker.Length)..];
            var slash = rest.IndexOf('\\');
            if (slash <= 0) return null;

            var packageFolder = rest[..slash];                 // Name_Version_Architecture_ResourceId_PublisherId
            var inside = rest[(slash + 1)..];
            var familyName = FamilyName(packageFolder);
            if (familyName is null) return null;

            var appId = AppId(Path.Combine(full[..(at + marker.Length)], packageFolder, "AppxManifest.xml"), inside);
            return appId is null ? null : $@"shell:AppsFolder\{familyName}!{appId}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or XmlException or ArgumentException
                                       or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>"SpotifyAB.SpotifyMusic_1.311.2657.0_x64__zpdnekdrzrea0" → "SpotifyAB.SpotifyMusic_zpdnekdrzrea0".</summary>
    internal static string? FamilyName(string packageFolder)
    {
        var parts = packageFolder.Split('_');
        if (parts.Length < 5 || parts[0].Length == 0 || parts[^1].Length == 0) return null;
        return $"{parts[0]}_{parts[^1]}";
    }

    /// <summary>
    /// The app of the package that runs this file; when none names it (Spotify.exe is started by its "Spotify" app through
    /// another file), the package's first app that shows in the Start menu.
    /// </summary>
    private static string? AppId(string manifest, string fileInside)
    {
        var doc = new XmlDocument();
        doc.Load(manifest);
        var apps = doc.SelectNodes("//*[local-name()='Application']")?.Cast<XmlElement>().ToList() ?? [];

        var exact = apps.FirstOrDefault(a => string.Equals(a.GetAttribute("Executable").Replace('/', '\\'), fileInside, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact.GetAttribute("Id");

        var listed = apps.FirstOrDefault(a =>
            a.SelectSingleNode("*[local-name()='VisualElements']") is not XmlElement visuals ||
            !string.Equals(visuals.GetAttribute("AppListEntry"), "none", StringComparison.OrdinalIgnoreCase));
        return (listed ?? apps.FirstOrDefault())?.GetAttribute("Id") is { Length: > 0 } id ? id : null;
    }
}
