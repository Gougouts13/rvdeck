using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace RVDeck;

/// <summary>Ce que la fenêtre principale met à disposition de la tablette.</summary>
public interface IDeck
{
    DeckPage RemotePage { get; }
    IReadOnlyList<string> RemoteTabs { get; }
    int RemoteTab { get; }
    /// <summary>Chemin du dossier ouvert, ou null sur une page.</summary>
    string? RemotePath { get; }
    void RemotePress(string page, int index);
    void RemoteGoTo(int tab);
    void RemoteStep(int delta);
    void RemoteBack();
}

/// <summary>
/// Affiche les touches sur un téléphone ou une tablette Android branché en USB.
/// Un petit serveur écoute seulement sur ce PC (127.0.0.1) ; adb le rend joignable par le câble, et par lui seul.
/// </summary>
public sealed class Tablette
{
    public enum Step { Off, NeedTool, NoDevice, Refused, Ready, Failed }

    const int KeySize = 126, Sharpness = 3;

    readonly IDeck deck;
    readonly DeckConfig config;
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly ConcurrentDictionary<string, byte[]> faces = new();
    readonly ConcurrentDictionary<string, string> gifs = new();
    readonly ConcurrentDictionary<Client, byte> clients = new();
    readonly HashSet<string> linked = new();
    TcpListener? listener;
    CancellationTokenSource? stop;
    string lastState = "";
    bool refreshing;

    public Step State { get; private set; } = Step.Off;
    public string Detail { get; private set; } = "";
    public event Action? Changed;
    public bool Connected => !clients.IsEmpty;

    public Tablette(IDeck deck, DeckConfig config) => (this.deck, this.config) = (deck, config);

    // ---- Marche et arrêt ----

    public void Start()
    {
        if (stop != null) return;
        if (config.TabletKey.Length != 32) config.TabletKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        try { Listen(config.TabletPort); }
        catch (SocketException)
        {
            try { Listen(0); }
            catch (SocketException e) { Set(Step.Failed, e.Message); return; }
        }
        config.TabletPort = ((IPEndPoint)listener!.LocalEndpoint).Port;
        stop = new CancellationTokenSource();
        _ = AcceptAsync(listener, stop.Token);
        _ = WatchAsync(stop.Token);
    }

    void Listen(int port)
    {
        var created = new TcpListener(IPAddress.Loopback, port) { ExclusiveAddressUse = true };
        created.Start();
        listener = created;
    }

    public void Stop()
    {
        if (stop == null) return;
        stop.Cancel();
        stop = null;
        listener!.Stop();
        foreach (var client in clients.Keys) client.Close();
        var (serials, port) = (linked.ToList(), config.TabletPort);
        linked.Clear();
        // La fermeture de RV Deck n'attend pas plus d'une seconde.
        Task.Run(() => Task.WhenAll(serials.Select(s => Adb.UnlinkAsync(s, port)))).Wait(1000);
        Set(Step.Off);
    }

    void Set(Step state, string detail = "")
    {
        if (State == state && Detail == detail) return;
        (State, Detail) = (state, detail);
        Changed?.Invoke();
    }

    // ---- Appareils branchés ----

    string Address => $"http://localhost:{config.TabletPort}/{config.TabletKey}/";

    async Task WatchAsync(CancellationToken token)
    {
        var tried = false;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var devices = await Adb.DevicesAsync();
                tried = false;
                if (token.IsCancellationRequested) return;
                linked.RemoveWhere(s => !devices.Any(d => d.Serial == s && d.State == "device"));
                foreach (var device in devices.Where(d => d.State == "device" && !linked.Contains(d.Serial)))
                {
                    await Adb.LinkAsync(device.Serial, config.TabletPort);
                    if (token.IsCancellationRequested) return;
                    linked.Add(device.Serial);
                    _ = OpenSoonAsync(device.Serial, token);
                }
                var ready = devices.Where(d => linked.Contains(d.Serial)).Select(d => d.Name).ToList();
                if (ready.Count > 0) Set(Step.Ready, string.Join(", ", ready));
                else Set(devices.Any(d => d.State is "unauthorized" or "authorizing") ? Step.Refused : Step.NoDevice);
            }
            catch (SocketException)
            {
                // adb n'est pas encore lancé.
                linked.Clear();
                if (Adb.Find() is not { } tool) Set(Step.NeedTool);
                else if (tried) Set(Step.Failed, "l'outil adb ne démarre pas.");
                else { tried = true; await Adb.StartServerAsync(tool); continue; }
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                if (!token.IsCancellationRequested) Set(Step.Failed, e.Message);
            }
            try { await Task.Delay(2500, token); } catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>Ouvre la page, sauf si elle était restée ouverte et s'est reconnectée toute seule.</summary>
    async Task OpenSoonAsync(string serial, CancellationToken token)
    {
        try { await Task.Delay(3000, token); } catch (OperationCanceledException) { return; }
        if (!Connected) await OpenAsync(serial);
    }

    public async Task OpenAllAsync() { foreach (var serial in linked.ToList()) await OpenAsync(serial); }

    async Task OpenAsync(string serial)
    {
        try { await Adb.OpenPageAsync(serial, Address); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or InvalidOperationException) { Set(Step.Failed, e.Message); }
    }

    // ---- Contenu envoyé ----

    /// <summary>À appeler quand une touche ou une page change ; les demandes rapprochées sont regroupées.</summary>
    public void Refresh()
    {
        if (refreshing || clients.IsEmpty) return;
        refreshing = true;
        ui.BeginInvoke(() =>
        {
            refreshing = false;
            var state = Describe();
            if (state == lastState) return;
            lastState = state;
            foreach (var client in clients.Keys) client.Send(state);
        }, DispatcherPriority.Background);
    }

    public void Toast(string message)
    {
        if (clients.IsEmpty) return;
        var text = new JsonObject { ["toast"] = message }.ToJsonString();
        foreach (var client in clients.Keys) client.Send(text);
    }

    string Describe()
    {
        if (faces.Count > 300) faces.Clear();
        var keys = new JsonArray();
        foreach (var button in deck.RemotePage.Buttons) keys.Add(DescribeKey(button));
        return new JsonObject
        {
            ["page"] = deck.RemotePage.Id, ["path"] = deck.RemotePath, ["tab"] = deck.RemoteTab,
            ["tabs"] = new JsonArray(deck.RemoteTabs.Select(t => (JsonNode?)t).ToArray()), ["keys"] = keys
        }.ToJsonString();
    }

    JsonObject DescribeKey(DeckButton button)
    {
        var key = new Button { Style = (Style)Application.Current.FindResource("DeckKey"), Margin = new Thickness(0) };
        FrameworkElement? animated = null;
        var isGif = button.Image != "" && Path.GetExtension(button.Image).Equals(".gif", StringComparison.OrdinalIgnoreCase);
        if (!button.IsEmpty)
        {
            key.Background = KeyFace.ParseBrush(button.Color);
            key.Content = KeyFace.Build(button, isGif ? element => animated = element : null);
        }
        key.Measure(new Size(KeySize, KeySize));
        key.Arrange(new Rect(0, 0, KeySize, KeySize));
        key.UpdateLayout();

        var result = new JsonObject { ["name"] = KeyFace.Title(button), ["empty"] = button.IsEmpty };
        if (animated != null)
        {
            // Le gif est joué par l'appareil : la touche est dessinée sans lui, sur fond transparent.
            var box = animated.TransformToAncestor(key).TransformBounds(new Rect(animated.RenderSize));
            key.Background = Brushes.Transparent;
            key.UpdateLayout();
            gifs[button.Image] = Store.ImagePath(button.Image);
            result["gif"] = button.Image;
            result["fill"] = button.ImageFill;
            result["color"] = button.Color;
            result["box"] = new JsonArray(new[] { box.X, box.Y, box.Width, box.Height }.Select(v => (JsonNode?)Math.Round(v * 100 / KeySize, 2)).ToArray());
        }
        var bitmap = new RenderTargetBitmap(KeySize * Sharpness, KeySize * Sharpness, 96 * Sharpness, 96 * Sharpness, PixelFormats.Pbgra32);
        bitmap.Render(key);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        using var memory = new MemoryStream();
        encoder.Save(memory);
        var data = memory.ToArray();
        var id = Convert.ToHexString(SHA256.HashData(data))[..24];
        faces[id] = data;
        result["face"] = id;
        return result;
    }

    // ---- Messages reçus ----

    void Handle(string text)
    {
        if (JsonNode.Parse(text) is not JsonObject message) return;
        int Number() => message["i"] is JsonValue v && v.TryGetValue<int>(out var i) ? i : -1;
        switch ((string?)message["a"])
        {
            case "press": deck.RemotePress((string?)message["page"] ?? "", Number()); break;
            case "page": deck.RemoteGoTo(Number()); break;
            case "step": deck.RemoteStep(Number() > 0 ? 1 : -1); break;
            case "back": deck.RemoteBack(); break;
        }
    }

    // ---- Serveur local ----

    sealed class Client
    {
        readonly WebSocket socket;
        readonly System.Threading.Channels.Channel<string> queue = System.Threading.Channels.Channel.CreateUnbounded<string>();
        public Client(WebSocket socket) { this.socket = socket; _ = PumpAsync(); }
        public void Send(string text) => queue.Writer.TryWrite(text);
        public void Close() { queue.Writer.TryComplete(); socket.Abort(); }

        async Task PumpAsync()
        {
            try
            {
                await foreach (var text in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                    await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is WebSocketException or IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
        }
    }

    async Task AcceptAsync(TcpListener server, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var connection = await server.AcceptTcpClientAsync(token);
                _ = Task.Run(() => ServeAsync(connection, token), CancellationToken.None);
            }
            catch (Exception e) when (e is SocketException or OperationCanceledException or ObjectDisposedException) { if (token.IsCancellationRequested) return; }
        }
    }

    async Task ServeAsync(TcpClient connection, CancellationToken token)
    {
        using (connection)
        {
            try
            {
                connection.NoDelay = true;
                var stream = connection.GetStream();
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
                limit.CancelAfter(10000);
                var (target, headers) = await ReadRequestAsync(stream, limit.Token);

                // Seule cette adresse est acceptée, et seulement avec la clé secrète : une page web ouverte ailleurs ne peut rien faire.
                var host = headers.GetValueOrDefault("host", "");
                var prefix = "/" + config.TabletKey + "/";
                var allowed = (host == $"localhost:{config.TabletPort}" || host == $"127.0.0.1:{config.TabletPort}") && target.Length >= prefix.Length
                    && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(target[..prefix.Length]), Encoding.UTF8.GetBytes(prefix));
                if (!allowed) { await ReplyAsync(stream, "404 Not Found", "text/plain", Array.Empty<byte>(), false, limit.Token); return; }

                var path = target[prefix.Length..];
                if (path == "ws") await TalkAsync(stream, host, headers, token);
                else if (path == "") await ReplyAsync(stream, "200 OK", "text/html; charset=utf-8", Page, false, limit.Token);
                else if (path.StartsWith("img/") && faces.TryGetValue(path[4..], out var face)) await ReplyAsync(stream, "200 OK", "image/png", face, true, limit.Token);
                else if (path.StartsWith("gif/") && gifs.TryGetValue(path[4..], out var file)) await ReplyAsync(stream, "200 OK", "image/gif", await File.ReadAllBytesAsync(file, limit.Token), true, token);
                else await ReplyAsync(stream, "404 Not Found", "text/plain", Array.Empty<byte>(), false, limit.Token);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException
                or WebSocketException or InvalidOperationException or UnauthorizedAccessException) { }
        }
    }

    static readonly byte[] Page = ReadPage();

    static byte[] ReadPage()
    {
        using var source = typeof(Tablette).Assembly.GetManifestResourceStream("tablette.html")!;
        using var copy = new MemoryStream();
        source.CopyTo(copy);
        return copy.ToArray();
    }

    static async Task<(string Target, Dictionary<string, string> Headers)> ReadRequestAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[16384];
        var length = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(length), token);
            if (read == 0) throw new IOException();
            length += read;
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0) break;
            if (length == buffer.Length) throw new IOException();
        }
        var lines = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n");
        if (lines[0].Split(' ') is not ["GET", var target, _]) throw new IOException();
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines.Skip(1).TakeWhile(l => l != ""))
            if (line.IndexOf(':') is > 0 and var colon) headers[line[..colon]] = line[(colon + 1)..].Trim();
        return (target, headers);
    }

    static async Task ReplyAsync(Stream stream, string status, string type, byte[] body, bool keep, CancellationToken token)
    {
        var head = $"HTTP/1.1 {status}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n" +
            $"Cache-Control: {(keep ? "private, max-age=31536000, immutable" : "no-store")}\r\nX-Content-Type-Options: nosniff\r\n" +
            "X-Frame-Options: DENY\r\nReferrer-Policy: no-referrer\r\nCross-Origin-Resource-Policy: same-origin\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), token);
        await stream.WriteAsync(body, token);
        await stream.FlushAsync(token);
    }

    async Task TalkAsync(Stream stream, string host, Dictionary<string, string> headers, CancellationToken token)
    {
        if (headers.GetValueOrDefault("origin") != "http://" + host || !headers.TryGetValue("sec-websocket-key", out var key)) return;
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), token);
        using var socket = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.FromSeconds(20) });
        var client = new Client(socket);
        try
        {
            await ui.InvokeAsync(() =>
            {
                clients[client] = 0;
                lastState = Describe();
                client.Send(lastState);
                Changed?.Invoke();
            });
            var buffer = new byte[4096];
            while (true)
            {
                var part = await socket.ReceiveAsync(buffer, token);
                if (part.MessageType != WebSocketMessageType.Text || !part.EndOfMessage) return;
                var text = Encoding.UTF8.GetString(buffer, 0, part.Count);
                await ui.InvokeAsync(() => { try { Handle(text); } catch (Exception e) when (e is JsonException or InvalidOperationException) { } });
            }
        }
        finally
        {
            clients.TryRemove(client, out _);
            client.Close();
            _ = ui.BeginInvoke(() => Changed?.Invoke());
        }
    }
}

/// <summary>Dialogue avec adb, l'outil de Google qui parle aux appareils Android par USB.</summary>
public static class Adb
{
    const string Download = "https://dl.google.com/android/repository/platform-tools-latest-windows.zip";
    static string Folder => Path.Combine(Store.DataDir, "adb");

    public record Device(string Serial, string State, string Name);

    /// <summary>adb déjà présent sur ce PC, ou null.</summary>
    public static string? Find()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[] { Folder, Path.Combine(local, "Android", "Sdk", "platform-tools"), Path.Combine(home, "Android", "Sdk", "platform-tools"), Path.Combine(home, "Android", "platform-tools") }
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(Path.IsPathFullyQualified))
            .Select(f => Path.Combine(f, "adb.exe")).FirstOrDefault(File.Exists);
    }

    public static async Task InstallAsync()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        using var archive = new ZipArchive(new MemoryStream(await http.GetByteArrayAsync(Download)));
        Directory.CreateDirectory(Folder);
        foreach (var entry in archive.Entries.Where(e => e.Name is "adb.exe" or "NOTICE.txt" || e.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)))
            entry.ExtractToFile(Path.Combine(Folder, entry.Name), true);
        if (Find() == null) throw new IOException("adb est absent du fichier reçu.");
    }

    public static async Task StartServerAsync(string tool)
    {
        // Pas de sortie redirigée : le serveur en hériterait et on l'attendrait sans fin.
        using var process = Process.Start(new ProcessStartInfo(tool, "start-server") { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(tool)! });
        if (process != null) await Task.WhenAny(process.WaitForExitAsync(), Task.Delay(10000));
    }

    // Protocole du serveur adb : 4 chiffres hexadécimaux pour la longueur, puis la demande ; réponse OKAY ou FAIL.

    static async Task<T> AskAsync<T>(string? serial, string service, Func<NetworkStream, CancellationToken, Task<T>> read)
    {
        using var limit = new CancellationTokenSource(8000);
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, 5037, limit.Token);
        var stream = client.GetStream();
        if (serial != null) await SendAsync(stream, "host:transport:" + serial, limit.Token);
        await SendAsync(stream, service, limit.Token);
        return await read(stream, limit.Token);
    }

    static async Task SendAsync(NetworkStream stream, string text, CancellationToken token)
    {
        var data = Encoding.UTF8.GetBytes(text);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(data.Length.ToString("x4")).Concat(data).ToArray(), token);
        await StatusAsync(stream, token);
    }

    static async Task<string> TextAsync(NetworkStream stream, int count, CancellationToken token)
    {
        var data = new byte[count];
        await stream.ReadExactlyAsync(data, token);
        return Encoding.UTF8.GetString(data);
    }

    static async Task<string> BlockAsync(NetworkStream stream, CancellationToken token)
    {
        var size = await TextAsync(stream, 4, token);
        return int.TryParse(size, System.Globalization.NumberStyles.HexNumber, null, out var count) ? await TextAsync(stream, count, token) : throw new IOException("réponse d'adb illisible.");
    }

    static async Task StatusAsync(NetworkStream stream, CancellationToken token)
    {
        if (await TextAsync(stream, 4, token) == "OKAY") return;
        throw new IOException("adb : " + await BlockAsync(stream, token));
    }

    /// <summary>Appareils branchés en USB (les émulateurs et les liaisons Wi-Fi sont ignorés).</summary>
    public static async Task<List<Device>> DevicesAsync()
    {
        var text = await AskAsync(null, "host:devices-l", BlockAsync);
        return text.Split('\n').Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(w => w.Length >= 2 && !w[0].Contains(':') && !w[0].StartsWith("emulator-"))
            .Select(w => new Device(w[0], w[1], w.FirstOrDefault(p => p.StartsWith("model:"))?[6..].Replace('_', ' ') ?? w[0])).ToList();
    }

    public static Task LinkAsync(string serial, int port) =>
        AskAsync(serial, $"reverse:forward:tcp:{port};tcp:{port}", async (stream, token) => { await StatusAsync(stream, token); return true; });

    public static async Task UnlinkAsync(string serial, int port)
    {
        try { await AskAsync(serial, $"reverse:killforward:tcp:{port}", async (stream, token) => { await StatusAsync(stream, token); return true; }).ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or SocketException or OperationCanceledException) { }
    }

    /// <summary>Ouvre une adresse dans le navigateur de l'appareil.</summary>
    public static async Task OpenPageAsync(string serial, string address)
    {
        var output = await AskAsync(serial, $"shell:am start -a android.intent.action.VIEW -d '{address}'", async (stream, token) => await new StreamReader(stream).ReadToEndAsync(token));
        if (output.Contains("Error")) throw new InvalidOperationException("l'appareil n'a pas pu ouvrir son navigateur.");
    }
}

/// <summary>Fenêtre « Tablette ou téléphone » : mise en marche, état et aide.</summary>
public sealed class TabletteWindow : Window
{
    public TabletteWindow(Window owner, Tablette tablet, DeckConfig config, Action save)
    {
        Native.DarkTitle(this);
        Native.KeepOnScreen(this);
        (Owner, Topmost, Title) = (owner, owner.Topmost, "Tablette ou téléphone");
        (Width, SizeToContent, ResizeMode, ShowInTaskbar) = (480, SizeToContent.Height, ResizeMode.NoResize, false);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = (Brush)FindResource("Panel");
        Foreground = (Brush)FindResource("Ink");

        TextBlock Caption(string text) => new() { Text = text, Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
        var on = new CheckBox { Content = "Afficher mes boutons sur l'appareil Android branché en USB", IsChecked = config.Tablet };
        var state = new TextBlock { FontSize = 15, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 16, 0, 0) };
        var help = Caption("");
        var open = new Button { Content = "Ouvrir sur l'appareil", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        var install = new Button { Content = "Télécharger adb (Google)…", Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 14, 0, 0) };
        var close = new Button { Content = "Fermer", IsCancel = true, Style = (Style)FindResource("Flat"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };

        void Show()
        {
            (state.Text, help.Text) = tablet.State switch
            {
                Tablette.Step.Off => ("Désactivé", "Coche la case, puis branche ton téléphone ou ta tablette Android avec un câble USB."),
                Tablette.Step.NeedTool => ("Il manque l'outil adb", "C'est le petit outil gratuit de Google qui relie un PC à un appareil Android. RV Deck peut le télécharger (environ 7 Mo) et le garder dans son dossier data."),
                Tablette.Step.NoDevice => ("Aucun appareil trouvé", "Branche l'appareil et active le « Débogage USB » :\n" +
                    "1. Paramètres > À propos du téléphone (ou de la tablette) > Informations sur le logiciel.\n" +
                    "2. Touche 7 fois « Numéro de version ».\n" +
                    "3. Paramètres > Options de développement > active « Débogage USB ».\n\n" +
                    "Sur un Samsung récent, si le réglage est grisé, désactive d'abord Paramètres > Sécurité et confidentialité > Blocage auto. " +
                    "Si rien n'apparaît, essaie un autre câble : certains ne font que charger."),
                Tablette.Step.Refused => ("Autorisation à donner sur l'appareil", "Déverrouille l'appareil : il demande « Autoriser le débogage USB ? ». Coche « Toujours autoriser » et accepte."),
                Tablette.Step.Ready when tablet.Connected => ("Connecté : " + tablet.Detail, "Tes boutons sont affichés sur l'appareil. Les actions se font sur ce PC. Tu peux fermer cette fenêtre et réduire RV Deck."),
                Tablette.Step.Ready => ("Appareil branché : " + tablet.Detail, "La page s'ouvre dans le navigateur de l'appareil. Déverrouille-le si besoin, puis touche l'écran pour passer en plein écran."),
                _ => ("Un problème est survenu", tablet.Detail)
            };
            open.Visibility = tablet.State == Tablette.Step.Ready ? Visibility.Visible : Visibility.Collapsed;
            install.Visibility = tablet.State == Tablette.Step.NeedTool ? Visibility.Visible : Visibility.Collapsed;
        }

        on.Click += (_, _) =>
        {
            config.Tablet = on.IsChecked == true;
            if (config.Tablet) tablet.Start(); else tablet.Stop();
            save();
            Show();
        };
        open.Click += async (_, _) => { open.IsEnabled = false; await tablet.OpenAllAsync(); open.IsEnabled = true; };
        install.Click += async (_, _) =>
        {
            if (MessageBox.Show(this, "Télécharger adb depuis le site de Google (dl.google.com) ?\n\nEn l'utilisant, tu acceptes les conditions du kit de développement Android : developer.android.com/studio/terms",
                "RV Deck", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            install.IsEnabled = false;
            state.Text = "Téléchargement…";
            try { await Adb.InstallAsync(); state.Text = "Outil installé, recherche de l'appareil…"; }
            catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
            {
                MessageBox.Show(this, "Téléchargement impossible : " + e.Message, "RV Deck", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            install.IsEnabled = true;
        };
        close.Click += (_, _) => Close();
        tablet.Changed += Show;
        Closed += (_, _) => tablet.Changed -= Show;
        Content = new StackPanel { Margin = new Thickness(22), Children = { on, state, help, open, install, close } };
        Show();
    }
}
