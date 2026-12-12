using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace TapDeck.Services;

/// <summary>One HTTP request read by <see cref="Server"/>.</summary>
internal sealed record Request(string Method, string Path, IReadOnlyDictionary<string, string> Query,
                               IReadOnlyDictionary<string, string> Headers, byte[] Body);

/// <summary>
/// The pure parts of the phone connection: which addresses count as the home network, tokens, the pairing link and reading a
/// request. No sockets and no windows, so they can be tested.
/// </summary>
internal static class Protocol
{
    /// <summary>The port TapDeck answers on: TCP (TLS) for the app, UDP for "where is TapDeck?".</summary>
    public const int Port = 47830;

    /// <summary>What the app broadcasts (UDP) to find TapDeck on the network; TapDeck answers with its info.</summary>
    public const string DiscoverMessage = "TapDeck-Discover-1";

    public const int MaxHeaderBytes = 16 * 1024;
    public const int MaxBodyBytes = 16 * 1024;

    /// <summary>
    /// True for addresses of the home network: loopback, the private ranges (10.x, 172.16–31.x, 192.168.x), link-local,
    /// 100.64/10 (carrier / VPN networks like Tailscale) and IPv6's local ranges. Anything from the internet is refused.
    /// </summary>
    public static bool IsHomeNetwork(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 100 && b[1] is >= 64 and <= 127);
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC;
        }

        return false;
    }

    /// <summary>The broadcast address of an IPv4 network (where a Wake-on-LAN packet reaches every PC of it). Null without a mask.</summary>
    public static IPAddress? Broadcast(IPAddress address, IPAddress? mask)
    {
        if (mask is null || address.AddressFamily != AddressFamily.InterNetwork) return null;
        var a = address.GetAddressBytes();
        var m = mask.GetAddressBytes();
        if (m.Length != 4 || m.All(b => b == 0)) return null;
        return new IPAddress([.. a.Select((b, i) => (byte)(b | ~m[i]))]);
    }

    /// <summary>The Host header names this PC by an address or a plain name, never a web domain (stops DNS rebinding).</summary>
    public static bool IsAcceptableHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim();

        if (host.StartsWith('['))
        {
            var end = host.IndexOf(']');
            return end > 1 && IPAddress.TryParse(host[1..end], out _);
        }

        var colon = host.LastIndexOf(':');
        if (colon >= 0) host = host[..colon];

        if (IPAddress.TryParse(host, out _)) return true;
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)) host = host[..^".local".Length];
        return host.Length is > 0 and <= 63 && host.All(c => char.IsAsciiLetterOrDigit(c) || c == '-');
    }

    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    public static string NewSecret() => Base64Url(RandomNumberGenerator.GetBytes(18));

    /// <summary>Six random digits (the code typed on the phone when the QR code can't be scanned).</summary>
    public static string NewCode() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Compares two secrets in constant time.</summary>
    public static bool SameSecret(string? a, string? b) =>
        a is not null && b is not null &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>
    /// What the pairing QR code holds: tapdeck://pair?v=1&amp;pc=…&amp;hosts=192.168.1.20,10.0.0.5&amp;port=47830&amp;fp=…&amp;s=…
    /// fp = the certificate's SHA-256 fingerprint (the app trusts only that certificate from then on), s = the one-time secret.
    /// </summary>
    public static string PairingLink(string pc, IEnumerable<string> hosts, int port, string fingerprint, string secret) =>
        "tapdeck://pair?v=1" +
        "&pc=" + Uri.EscapeDataString(pc) +
        "&hosts=" + Uri.EscapeDataString(string.Join(",", hosts)) +
        "&port=" + port +
        "&fp=" + fingerprint +
        "&s=" + secret;

    public static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>A device's name as shown here: trimmed, at most 40 characters, no control characters.</summary>
    public static string CleanDeviceName(string? name)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 40) clean = clean[..40].TrimEnd();
        return clean.Length == 0 ? "Unknown device" : clean;
    }

    /// <summary>The token sent as "Authorization: Bearer …", or null.</summary>
    public static string? BearerToken(IReadOnlyDictionary<string, string> headers)
    {
        if (!headers.TryGetValue("authorization", out var value)) return null;
        const string prefix = "Bearer ";
        return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && value.Length > prefix.Length
            ? value[prefix.Length..].Trim()
            : null;
    }

    /// <summary>Reads one request; null when it isn't valid or is too big (the connection is then closed without an answer).</summary>
    public static async Task<Request?> ReadRequestAsync(Stream stream, CancellationToken cancel)
    {
        var head = new MemoryStream();
        var buffer = new byte[4096];
        int headEnd;
        byte[] leftover;

        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancel);
            if (read == 0) return null;

            head.Write(buffer, 0, read);
            var data = head.GetBuffer().AsSpan(0, (int)head.Length);
            headEnd = data.IndexOf("\r\n\r\n"u8);

            if (headEnd >= 0)
            {
                leftover = data[(headEnd + 4)..].ToArray();
                break;
            }

            if (head.Length > MaxHeaderBytes) return null;
        }

        if (headEnd > MaxHeaderBytes) return null;

        var request = ParseHead(Encoding.ASCII.GetString(head.GetBuffer(), 0, headEnd));
        if (request is null) return null;

        var length = 0;
        if (request.Headers.TryGetValue("content-length", out var lengthText) &&
            (!int.TryParse(lengthText, out length) || length < 0 || length > MaxBodyBytes))
            return null;
        if (request.Headers.ContainsKey("transfer-encoding")) return null;

        var body = new byte[length];
        var have = Math.Min(leftover.Length, length);
        Array.Copy(leftover, body, have);

        while (have < length)
        {
            var read = await stream.ReadAsync(body.AsMemory(have, length - have), cancel);
            if (read == 0) return null;
            have += read;
        }

        return request with { Body = body };
    }

    /// <summary>"GET /api/deck?x=1 HTTP/1.1" and the header lines; null when they aren't valid.</summary>
    public static Request? ParseHead(string head)
    {
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length != 3 || !first[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return null;

        var method = first[0].ToUpperInvariant();
        var target = first[1];
        if (!target.StartsWith('/')) return null;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) return null;
            headers[line[..colon].Trim().ToLowerInvariant()] = line[(colon + 1)..].Trim();
        }

        var question = target.IndexOf('?');
        var path = Uri.UnescapeDataString(question >= 0 ? target[..question] : target);
        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (question >= 0)
        {
            foreach (var pair in target[(question + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = pair.IndexOf('=');
                var key = Uri.UnescapeDataString((eq >= 0 ? pair[..eq] : pair).Replace('+', ' '));
                query[key] = eq >= 0 ? Uri.UnescapeDataString(pair[(eq + 1)..].Replace('+', ' ')) : "";
            }
        }

        return new Request(method, path, query, headers, []);
    }
}
