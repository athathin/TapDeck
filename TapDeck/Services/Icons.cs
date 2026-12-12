using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TapDeck.Services;

/// <summary>
/// The picture of each button: the one the user chose, or Windows' own icon for the program / shortcut / file (the same as
/// Explorer shows). Made as a PNG of at most 256×256 for the phone. Shell calls must run on the UI (STA) thread.
/// </summary>
internal static class Icons
{
    public const int Size = 256;

    private static readonly Dictionary<string, (BitmapSource? Image, byte[]? Png)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A short id that changes whenever the picture would change (the phone keeps pictures by it).</summary>
    public static string Key(DeckButton b)
    {
        var target = TargetOf(b) ?? "";
        var cover = SteamCover(target);
        var source = b.IconFile is { } file ? "file:" + file + ":" + Stamp(file)
                   : cover is not null ? "cover:" + cover + ":" + Stamp(cover)
                   : "target:" + target + ":" + Stamp(target);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToLowerInvariant())))[..12].ToLowerInvariant();
    }

    /// <summary>The button's picture, or null when there is none (the phone then shows the label's first letter).</summary>
    public static BitmapSource? Image(DeckButton b) => Get(b).Image;

    public static byte[]? Png(DeckButton b) => Get(b).Png;

    private static (BitmapSource? Image, byte[]? Png) Get(DeckButton b)
    {
        var key = Key(b);
        if (Cache.TryGetValue(key, out var hit)) return hit;

        BitmapSource? image = null;
        try
        {
            var target = TargetOf(b);
            image = b.IconFile is { } file ? FromFile(file)
                  : target is null ? null
                  : SteamCover(target) is { } cover ? FromFile(cover)
                  : FromShell(target);
        }
        catch (Exception ex) when (ex is IOException or COMException or NotSupportedException or ArgumentException
                                       or UnauthorizedAccessException or FileFormatException) { }

        byte[]? png = null;
        if (image is not null)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            png = stream.ToArray();
        }

        if (Cache.Count > 500) Cache.Clear();
        return Cache[key] = (image, png);
    }

    /// <summary>What the picture comes from: the target (a "several things" button: its first step); null for the other kinds.</summary>
    /// <summary>(A symbol chosen for the key stands in for the program's icon: then there is none.)</summary>
    private static string? TargetOf(DeckButton b) => b.Symbol is { Length: > 0 } ? null : b.Kind switch
    {
        ButtonKinds.Open => b.Target,
        ButtonKinds.Multi => b.Steps?.FirstOrDefault(s => s.IsOpen && s.Target.Trim().Length > 0)?.Target,
        _ => null
    };

    private static readonly Dictionary<string, string?> Covers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A Steam game's cover picture (Steam keeps them in its library cache), for steam://rungameid/… links and the .url
    /// shortcuts Steam puts on the desktop. Null for anything else.
    /// </summary>
    public static string? SteamCover(string target)
    {
        target = target.Trim().Trim('"');
        if (target.Length == 0) return null;
        lock (Covers)
            if (Covers.TryGetValue(target, out var known)) return known;

        string? cover = null;
        try
        {
            var link = target;
            if (target.EndsWith(".url", StringComparison.OrdinalIgnoreCase) && File.Exists(target))
                link = File.ReadLines(target).FirstOrDefault(l => l.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))?[4..] ?? "";

            var match = System.Text.RegularExpressions.Regex.Match(link, @"^steam://(?:rungameid|run|launch)/(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && SteamFolder() is { } steam)
            {
                var id = match.Groups[1].Value;
                var cache = Path.Combine(steam, "appcache", "librarycache");
                cover = new[]
                {
                    Path.Combine(cache, id, "library_600x900.jpg"),
                    Path.Combine(cache, $"{id}_library_600x900.jpg"),
                    Path.Combine(cache, id, "header.jpg"),
                    Path.Combine(cache, $"{id}_header.jpg"),
                }.FirstOrDefault(File.Exists);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }

        lock (Covers) Covers[target] = cover;
        return cover;
    }

    private static string? SteamFolder()
    {
        var path = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        return path is not null && Directory.Exists(path) ? path.Replace('/', '\\') : null;
    }

    private static string Stamp(string path)
    {
        try { return File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString() : ""; }
        catch { return ""; }
    }

    /// <summary>A picture file, made at most 256 px on its longest side.</summary>
    private static BitmapSource FromFile(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource frame = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();

        var scale = Math.Min(1.0, (double)Size / Math.Max(frame.PixelWidth, frame.PixelHeight));
        if (scale < 1.0)
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        frame.Freeze();
        return frame;
    }

    /// <summary>Windows' own picture for a file, shortcut or link; null when Windows has none for it (e.g. steam://…).</summary>
    private static BitmapSource? FromShell(string target)
    {
        if (string.IsNullOrWhiteSpace(target)) return null;
        target = Environment.ExpandEnvironmentVariables(target.Trim().Trim('"'));

        // a link (steam://, https://) gets the icon of the program that opens it (Steam, the browser)
        if (target.Contains("://", StringComparison.Ordinal))
        {
            target = LinkHandler(target[..target.IndexOf(':')]) ?? "";
            if (target.Length == 0) return null;
        }
        if (!File.Exists(target) && !Directory.Exists(target) && !target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return null;

        var factoryId = typeof(IShellItemImageFactory).GUID;
        SHCreateItemFromParsingName(target, IntPtr.Zero, ref factoryId, out var factory);
        try
        {
            if (factory.GetImage(new NativeSize { Width = Size, Height = Size }, IconOnly | BiggerSizeOk, out var bitmap) != 0 || bitmap == IntPtr.Zero)
                return null;

            try { return ToBitmapSource(bitmap); }
            finally { DeleteObject(bitmap); }
        }
        finally
        {
            Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>The shell's bitmap with its see-through parts kept (CreateBitmapSourceFromHBitmap would draw them black).</summary>
    private static BitmapSource ToBitmapSource(IntPtr bitmap)
    {
        var section = new DibSection();
        if (GetObject(bitmap, Marshal.SizeOf<DibSection>(), ref section) == 0 || section.Bits == IntPtr.Zero || section.BitsPixel != 32)
        {
            var plain = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            plain.Freeze();
            return plain;
        }

        var width = section.Width;
        var height = Math.Abs(section.Height);
        var stride = section.WidthBytes;
        var pixels = new byte[stride * height];
        Marshal.Copy(section.Bits, pixels, 0, pixels.Length);

        if (section.HeaderHeight > 0)
        {
            var flipped = new byte[pixels.Length];
            for (var row = 0; row < height; row++)
                Buffer.BlockCopy(pixels, row * stride, flipped, (height - 1 - row) * stride, stride);
            pixels = flipped;
        }

        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        image.Freeze();
        return image;
    }

    /// <summary>Copies a picture the user chose into TapDeck's icons folder (so moving the original later doesn't break it).</summary>
    public static string Import(string source, string buttonId)
    {
        Directory.CreateDirectory(Paths.IconsFolder);
        // the picture must open; this throws when it isn't one
        _ = FromFile(source);
        var target = Path.Combine(Paths.IconsFolder, $"{buttonId}-{DateTime.UtcNow.Ticks}{Path.GetExtension(source).ToLowerInvariant()}");
        File.Copy(source, target, overwrite: true);
        return target;
    }

    /// <summary>Removes a copied picture once no button uses it.</summary>
    public static void Forget(string? file)
    {
        if (file is null || !file.StartsWith(Paths.IconsFolder, StringComparison.OrdinalIgnoreCase)) return;
        try { File.Delete(file); } catch { }
    }

    /// <summary>The program Windows opens links of this kind with ("steam" → steam.exe), or null.</summary>
    private static string? LinkHandler(string scheme)
    {
        const int IsProtocol = 0x1000;
        const int Executable = 2;
        uint length = 1024;
        var buffer = new StringBuilder((int)length);
        if (AssocQueryString(IsProtocol, Executable, scheme, null, buffer, ref length) != 0) return null;
        var exe = buffer.ToString();
        return File.Exists(exe) ? exe : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder output, ref uint length);

    private const int BiggerSizeOk = 0x1;
    private const int IconOnly = 0x4;

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize
    {
        public int Width;
        public int Height;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DibSection
    {
        public int Type;
        public int Width;
        public int Height;
        public int WidthBytes;
        public ushort Planes;
        public ushort BitsPixel;
        public IntPtr Bits;
        public int HeaderSize;
        public int HeaderWidth;
        public int HeaderHeight;
        public ushort HeaderPlanes;
        public ushort HeaderBitCount;
        public int Compression;
        public int SizeImage;
        public int XPelsPerMeter;
        public int YPelsPerMeter;
        public int ClrUsed;
        public int ClrImportant;
        public int Mask0;
        public int Mask1;
        public int Mask2;
        public IntPtr Section;
        public int Offset;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid id,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern int GetObject(IntPtr handle, int size, ref DibSection section);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
}
