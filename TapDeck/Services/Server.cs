using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;

namespace TapDeck.Services;

/// <summary>
/// The small server the phone app talks to: TLS only (TapDeck's own pinned certificate), home-network addresses only, and every
/// address except /api/info and /api/pair only for paired phones. A phone can only press the buttons set up on the PC: it can
/// never tell the PC what to run.
///
///   GET  /api/info                    → { app, api, pc, version, fingerprint }
///   POST /api/pair  { device, secret | code } → { token, pc }   (only while "Pair a phone" is open)
///   GET  /api/deck[?wait=&lt;revision&gt;[&amp;state=&lt;n&gt;]][&amp;pages=1]
///        → { revision, state, columns, rows, pages:[{ id, name }], buttons:[{ id, page, row, column, label, icon, controls, running }] }
///          + autoPage (the page for the app in front), and per button kind, detail, active, level, symbol, confirm, tile,
///          seconds (timer tiles), color. Only the pages chosen for the phone on the PC (all unless chosen).
///          (with wait: answers when the deck changes, or a live value changes when state is given, or after 25 s)
///   GET  /api/buttons/{id}/icon       → image/png
///   POST /api/buttons/{id}/press      → { ok, focused } or { error }   (an open app is brought to the front)
///   POST /api/buttons/{id}/close      → panel (the app's windows are asked to close)
///   POST /api/buttons/{id}/level { level } → { ok, level }   (a volume slider, 0–100)
///   GET  /api/wake                    → { targets:[{ mac, broadcast, wired }] }   (for Wake-on-LAN while the PC sleeps)
///   POST /api/unpair
/// UDP: "TapDeck-Discover-1" on the same port is answered with the /api/info JSON.
/// </summary>
internal sealed class Server : IDisposable
{
    private const int MaxConnections = 48;
    private static readonly TimeSpan LongPoll = TimeSpan.FromSeconds(25);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // plain apostrophes and accents (this JSON never goes into a web page)
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Dispatcher _dispatcher;
    private readonly TcpListener _listener;
    private readonly UdpClient? _discovery;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _slots = new(MaxConnections);

    /// <summary>A button was pressed from a phone (what happened, and null or the error). Raised on the UI thread.</summary>
    public event Action<string, string, string?>? Pressed;

    public Server(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        _listener = new TcpListener(IPAddress.IPv6Any, Protocol.Port);
        _listener.Server.DualMode = true;
        _listener.Start();   // throws when the port is taken

        try
        {
            _discovery = new UdpClient(new IPEndPoint(IPAddress.Any, Protocol.Port));
        }
        catch (SocketException)
        {
            _discovery = null;   // the phone can still be given the address by the QR code
        }

        _ = AcceptLoopAsync();
        if (_discovery is not null) _ = DiscoveryLoopAsync(_discovery);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try { _listener.Stop(); } catch { }
        _discovery?.Dispose();
    }

    /// <summary>This PC's IPv4 addresses on the home network, the network with a router first.</summary>
    public static List<string> HomeAddresses()
    {
        var found = new List<(string Address, bool HasGateway)>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                var props = nic.GetIPProperties();
                var hasGateway = props.GatewayAddresses.Any(g => !g.Address.Equals(IPAddress.Any) &&
                                                                 g.Address.AddressFamily == AddressFamily.InterNetwork);

                foreach (var address in props.UnicastAddresses.Select(u => u.Address))
                {
                    if (address.AddressFamily != AddressFamily.InterNetwork || !Protocol.IsHomeNetwork(address)) continue;
                    if (address.GetAddressBytes() is [169, 254, ..]) continue;
                    found.Add((address.ToString(), hasGateway));
                }
            }
        }
        catch (NetworkInformationException) { }

        return found.OrderByDescending(f => f.HasGateway).Select(f => f.Address).Distinct().ToList();
    }

    // ---------- connections ----------

    private async Task AcceptLoopAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }

            _ = ServeAsync(client);
        }
    }

    private async Task ServeAsync(TcpClient client)
    {
        using (client)
        {
            if (client.Client.RemoteEndPoint is not IPEndPoint remote || !Protocol.IsHomeNetwork(remote.Address)) return;
            if (!await _slots.WaitAsync(0)) return;

            SslStream? tls = null;
            try
            {
                client.NoDelay = true;
                Request? request;

                using (var reading = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
                {
                    reading.CancelAfter(TimeSpan.FromSeconds(10));

                    // only TLS: a plain request (first byte isn't a TLS handshake's 0x16) gets a short plain answer
                    var first = new byte[1];
                    if (await client.Client.ReceiveAsync(first, SocketFlags.Peek, reading.Token) == 0) return;
                    if (first[0] != 0x16)
                    {
                        await WriteAsync(client.GetStream(), Error(400, "TapDeck only talks to its phone app (encrypted connection)."),
                                         false, reading.Token);
                        await HangUpAsync(client, client.GetStream());
                        return;
                    }

                    tls = new SslStream(client.GetStream(), leaveInnerStreamOpen: true);
                    await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                    {
                        ServerCertificate = Certificate.Get(),
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        ClientCertificateRequired = false
                    }, reading.Token);

                    request = await Protocol.ReadRequestAsync(tls, reading.Token);
                }
                if (request is null) return;

                Response response;
                try
                {
                    response = await HandleAsync(request);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Write(ex, $"{request.Method} {request.Path}");
                    response = Error(500, "Something went wrong on the PC.");
                }

                using var writing = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                writing.CancelAfter(TimeSpan.FromSeconds(30));
                await WriteAsync(tls, response, request.Method == "HEAD", writing.Token);

                await tls.ShutdownAsync();   // (TLS's own "that's all")
                await HangUpAsync(client, tls);
            }
            catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException
                                           or AuthenticationException)
            {
                // the phone went away, or its handshake failed
            }
            finally
            {
                tls?.Dispose();
                _slots.Release();
            }
        }
    }

    /// <summary>
    /// Says "that's all" and lets the other side hang up first: closing at once, with anything of theirs still unread, resets
    /// the connection and they can lose the end of the answer.
    /// </summary>
    private async Task HangUpAsync(TcpClient client, Stream stream)
    {
        client.Client.Shutdown(SocketShutdown.Send);
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        closing.CancelAfter(TimeSpan.FromSeconds(3));
        var drain = new byte[512];
        while (await stream.ReadAsync(drain, closing.Token) > 0) { }
    }

    private sealed record Response(int Status, string ContentType, byte[] Body, string? CacheControl = null);

    private static async Task WriteAsync(Stream stream, Response response, bool headOnly, CancellationToken cancel)
    {
        var head = new StringBuilder()
            .Append($"HTTP/1.1 {response.Status} {Reason(response.Status)}\r\n")
            .Append($"Content-Type: {response.ContentType}\r\n")
            .Append($"Content-Length: {response.Body.Length}\r\n")
            .Append($"Cache-Control: {response.CacheControl ?? "no-store"}\r\n")
            .Append("X-Content-Type-Options: nosniff\r\n")
            .Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), cancel);
        if (!headOnly) await stream.WriteAsync(response.Body, cancel);
        await stream.FlushAsync(cancel);
    }

    private static string Reason(int status) => status switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        404 => "Not Found",
        405 => "Method Not Allowed",
        409 => "Conflict",
        _ => "Internal Server Error"
    };

    private static Response Ok(object value) =>
        new(200, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(value, Json));

    private static Response Error(int status, string message) =>
        new(status, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(new { error = message }, Json));

    // ---------- what each address does ----------

    private async Task<Response> HandleAsync(Request request)
    {
        if (!Protocol.IsAcceptableHost(request.Headers.GetValueOrDefault("host")))
            return Error(400, "Use this PC's address.");

        var path = request.Path.TrimEnd('/');
        var method = request.Method == "HEAD" ? "GET" : request.Method;

        switch (method, path)
        {
            case ("GET", "/api/info"):
                return Ok(Info());
            case ("POST", "/api/pair"):
                return Pair(request);
        }

        var device = Devices.Find(Protocol.BearerToken(request.Headers));
        if (device is null) return Error(401, "This phone isn't paired with TapDeck on this PC.");

        if (path.StartsWith("/api/buttons/", StringComparison.Ordinal))
        {
            var parts = path["/api/buttons/".Length..].Split('/');
            if (parts.Length == 3 && parts[1] == "controls" && method == "POST") return await ControlAsync(parts[0], parts[2]);
            if (parts.Length != 2) return Error(404, "Not found.");

            return (method, parts[1]) switch
            {
                ("GET", "icon") => await IconAsync(parts[0]),
                ("POST", "press") => await PressAsync(parts[0]),
                ("POST", "close") => await CloseAsync(parts[0]),
                ("POST", "level") => await LevelAsync(parts[0], request),
                ("GET", "panel") => await PanelAsync(parts[0]),
                ("GET", "art") => Art(parts[0], request.Query.GetValueOrDefault("key")),
                _ => Error(405, "Not allowed.")
            };
        }

        return (method, path) switch
        {
            ("GET", "/api/deck") => await DeckAsync(request),
            ("GET", "/api/wake") => Ok(new { targets = WakeTargets() }),
            ("POST", "/api/unpair") => Unpair(device),
            _ => Error(404, "Not found.")
        };
    }

    private static object Info() => new
    {
        app = "TapDeck",
        api = 1,
        pc = Environment.MachineName,
        version = App.VersionText,
        port = Protocol.Port,
        fingerprint = Fingerprint()
    };

    private static string? Fingerprint()
    {
        try { return Certificate.Fingerprint(); }
        catch { return null; }
    }

    private sealed record PairBody(string? Device, string? Secret, string? Code);

    private static Response Pair(Request request)
    {
        PairBody? body;
        try { body = JsonSerializer.Deserialize<PairBody>(request.Body, Json); }
        catch (JsonException) { body = null; }
        if (body is null) return Error(400, "Send the phone's name and the code.");

        var (token, error) = Pairing.TryPair(body.Device, body.Secret, body.Code);
        return token is null ? Error(401, error ?? "Pairing failed.") : Ok(new { token, pc = Environment.MachineName });
    }

    /// <summary>
    /// The deck. ?wait=revision holds the answer until the deck changes; with &amp;state=… also until one of its apps opens or
    /// closes. Phones that know pages ask with &amp;pages=1; older ones get the first page only.
    /// </summary>
    private async Task<Response> DeckAsync(Request request)
    {
        if (long.TryParse(request.Query.GetValueOrDefault("wait"), out var known))
        {
            using var either = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            var waits = new List<Task> { DeckStore.WaitForChangeAsync(known, LongPoll, either.Token) };
            if (long.TryParse(request.Query.GetValueOrDefault("state"), out var state))
                waits.Add(LiveState.WaitForChangeAsync(state, LongPoll, either.Token));
            await Task.WhenAny(waits);
            either.Cancel();
            _stop.Token.ThrowIfCancellationRequested();
        }

        // (looked up after the wait: the phone may have been removed, or given other pages, meanwhile)
        if (Devices.Find(Protocol.BearerToken(request.Headers)) is not { } device)
            return Error(401, "This phone isn't paired with TapDeck on this PC.");

        var deck = DeckStore.Snapshot();
        // the pages chosen for this phone on the PC (all, unless chosen)
        var pages = deck.Pages.Where(p => device.Shows(deck, p.Id)).ToList();
        var withPages = request.Query.GetValueOrDefault("pages") == "1";
        var visible = deck.Buttons.Where(b => deck.IsVisible(b) && (withPages ? pages.Any(p => p.Id == b.Page) : b.Page == pages[0].Id)).ToList();
        var icons = await IconKeysAsync(deck);
        var stateNow = LiveState.Version;
        var running = LiveState.Running();
        var details = LiveState.Details();

        return Ok(new
        {
            revision = deck.Revision,
            state = stateNow,
            columns = deck.Columns,
            rows = deck.Rows,
            pages = pages.Select(p => new { id = p.Id, name = p.Name }).ToList(),
            // the page for the app in front on the PC (the phone goes to it, and back when that app leaves the front)
            autoPage = LiveState.AutoPage is { } auto && pages.Any(p => p.Id == auto) ? auto : null,
            buttons = visible.OrderBy(b => deck.Pages.FindIndex(p => p.Id == b.Page)).ThenBy(b => b.Slot).Select(b => new
            {
                id = b.Id,
                page = b.Page,
                row = b.Slot / Deck.MaxColumns,
                column = b.Slot % Deck.MaxColumns,
                label = b.Label,
                // (a symbol chosen for the key replaces its program's icon; a picture chosen for it wins over both)
                icon = icons[b.Id],
                controls = b.Kind == ButtonKinds.Open ? b.Controls?.Count ?? 0 : 0,
                // null: TapDeck can't tell which app it is (a web link, a document)
                running = LiveState.AppOf(b) is { } app ? running.Contains(app) : (bool?)null,
                kind = b.Kind,
                // the sound output playing now, the CPU use, the song…
                detail = details.GetValueOrDefault(b.Id)?.Detail,
                // on: a muted mic or sound, the screen setting in use
                active = details.GetValueOrDefault(b.Id)?.Active,
                // a volume slider's level, 0–100
                level = details.GetValueOrDefault(b.Id)?.Level,
                symbol = ButtonKinds.Symbol(b, details.GetValueOrDefault(b.Id)),
                confirm = b.Confirm,
                tile = b.Kind == ButtonKinds.Info ? b.Tile : null,
                seconds = b.Kind == ButtonKinds.Info && b.Tile == "timer" ? b.TimerSeconds : (int?)null,
                color = b.Color
            }).ToList()
        });
    }

    private sealed record IconKeys(long Revision, Dictionary<string, string?> Keys);
    private volatile IconKeys? _iconKeys;   // (swapped whole, so phones' threads never see half of it)

    /// <summary>
    /// Each button's picture key (null: no picture), worked out once per deck revision: phones ask again every time a live
    /// value changes (every two seconds with a CPU tile), and the pictures only change with the deck.
    /// </summary>
    private async Task<Dictionary<string, string?>> IconKeysAsync(Deck deck)
    {
        if (_iconKeys is { } known && known.Revision == deck.Revision) return known.Keys;
        var keys = await _dispatcher.InvokeAsync(() => deck.Buttons.ToDictionary(b => b.Id, b => Icons.Png(b) is null ? null : Icons.Key(b)));
        _iconKeys = new IconKeys(deck.Revision, keys);
        return keys;
    }

    private async Task<Response> IconAsync(string id)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "No such button.");
        var png = await _dispatcher.InvokeAsync(() => Icons.Png(button));
        // the phone asks for it by its key, so it may keep it as long as it likes
        return png is null ? Error(404, "This button has no picture.") : new Response(200, "image/png", png, "private, max-age=31536000");
    }

    private async Task<Response> PressAsync(string id)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "That button isn't on the deck any more.");

        var result = await ButtonActions.PressAsync(button, _dispatcher);
        if (button.Kind != ButtonKinds.Info)
            _ = _dispatcher.BeginInvoke(() => Pressed?.Invoke(button.Label, result.Done, result.Error));
        return result.Error is null ? Ok(new { ok = true, focused = result.Focused }) : Error(409, result.Error);
    }

    private static string Shown(string label) => ButtonActions.Shown(label);

    private sealed record LevelBody(int? Level);

    /// <summary>A volume slider dragged on the phone: { level: 0–100 }.</summary>
    private static async Task<Response> LevelAsync(string id, Request request)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "That button isn't on the deck any more.");
        LevelBody? body;
        try { body = JsonSerializer.Deserialize<LevelBody>(request.Body, Json); }
        catch (JsonException) { body = null; }
        if (body?.Level is not { } level || level is < 0 or > 100) return Error(400, "Send a level from 0 to 100.");

        var result = await ButtonActions.SetLevelAsync(button, level);
        return result.Error is null ? Ok(new { ok = true, level }) : Error(409, result.Error);
    }

    /// <summary>Closes the button's app (its windows, as their ✕ would); the answer is the panel as it is afterwards.</summary>
    private async Task<Response> CloseAsync(string id)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "That button isn't on the deck any more.");
        if (LiveState.AppOf(button) is not { } app) return Error(409, "TapDeck can't tell which app this button opens.");

        var error = await _dispatcher.InvokeAsync(() => WindowFocus.Close(app));
        _ = _dispatcher.BeginInvoke(() => Pressed?.Invoke(button.Label, $"Closed {Shown(button.Label)}", error));
        if (error is not null) return Error(409, error);

        // (a moment for the app to go)
        for (var i = 0; i < 15 && LiveState.IsRunning(app); i++) await Task.Delay(100);
        return Ok(await ControlRunner.PanelAsync(button));
    }

    // ---------- extra controls (the phone's long-press panel) ----------

    private static async Task<Response> PanelAsync(string id)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "That button isn't on the deck any more.");
        return Ok(await ControlRunner.PanelAsync(button));
    }

    private async Task<Response> ControlAsync(string id, string controlId)
    {
        if (DeckStore.Find(id) is not { } button) return Error(404, "That button isn't on the deck any more.");
        if (button.Controls?.FirstOrDefault(c => c.Id == controlId) is not { } control) return Error(404, "That control was removed on the PC.");

        var app = ControlRunner.AppOf(button);
        var toggle = control is { Kind: "media", Action: "play-pause" };
        var wasPlaying = toggle ? await Media.IsPlayingAsync(app) : null;

        string? error;
        try
        {
            error = await ControlRunner.RunAsync(button, control);

            // apps take a moment to say they are playing / paused: wait for it (up to a second), so the answer shows it
            if (error is null && wasPlaying is not null)
                for (var i = 0; i < 10 && await Media.IsPlayingAsync(app) == wasPlaying; i++)
                    await Task.Delay(100);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Write(ex, $"control {control.Kind}/{control.Action}");
            error = "That didn't work on the PC.";
        }

        _ = _dispatcher.BeginInvoke(() => Pressed?.Invoke($"{Shown(button.Label)}: {control.Label}", $"{Shown(button.Label)}: {control.Label}", error));
        if (error is not null) return Error(409, error);

        // (next / previous: a moment for the new song's name to arrive)
        if (control.Kind == "media" && !toggle) await Task.Delay(400);
        return Ok(await ControlRunner.PanelAsync(button));
    }

    private static Response Art(string id, string? key)
    {
        if (DeckStore.Find(id) is not { } button || key is null) return Error(404, "No picture.");
        return Media.ArtFor(ControlRunner.AppOf(button), key) is { } bytes
            ? new Response(200, bytes.Length > 3 && bytes[0] == 0x89 ? "image/png" : "image/jpeg", bytes, "private, max-age=86400")
            : Error(404, "No picture.");
    }

    private static Response Unpair(Devices.Device device)
    {
        Devices.Remove(device.Id);
        return Ok(new { ok = true });
    }

    /// <summary>This PC's network cards (MAC) and their network's broadcast address, for Wake-on-LAN.</summary>
    private static List<object> WakeTargets()
    {
        var targets = new List<object>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up ||
                    nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                var mac = nic.GetPhysicalAddress().GetAddressBytes();
                if (mac.Length != 6) continue;

                foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork || !Protocol.IsHomeNetwork(unicast.Address)) continue;
                    targets.Add(new
                    {
                        mac = Convert.ToHexString(mac),
                        broadcast = Protocol.Broadcast(unicast.Address, unicast.IPv4Mask)?.ToString(),
                        wired = nic.NetworkInterfaceType != NetworkInterfaceType.Wireless80211
                    });
                }
            }
        }
        catch (NetworkInformationException) { }

        return targets;
    }

    // ---------- "where is TapDeck?" ----------

    private async Task DiscoveryLoopAsync(UdpClient udp)
    {
        var answer = JsonSerializer.SerializeToUtf8Bytes(Info(), Json);

        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var received = await udp.ReceiveAsync(_stop.Token);
                if (!Protocol.IsHomeNetwork(received.RemoteEndPoint.Address)) continue;
                if (Encoding.ASCII.GetString(received.Buffer) != Protocol.DiscoverMessage) continue;
                await udp.SendAsync(answer, received.RemoteEndPoint, _stop.Token);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                // (Windows reports an earlier answer that couldn't be delivered: keep listening)
            }
        }
    }
}
