using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RVDeck;

public record ElgatoAction(ElgatoPlugin Plugin, string Uuid, string Name, string InspectorPath, string[] StateImages, bool AutoState)
{
    public override string ToString() => Name;
}

public class ElgatoPlugin
{
    public string Uuid = "", Name = "", Version = "", Folder = "", CodePath = "";
    public List<ElgatoAction> Actions = new();
}

/// <summary>
/// Fait tourner des plugins Stream Deck : le plugin est un programme qui dialogue avec RV Deck
/// en JSON par WebSocket local, selon le protocole public du SDK Elgato.
/// Tout l'état est lu et modifié sur le fil de l'interface.
/// </summary>
public static class Elgato
{
    const string Device = "RVDECK0000000001", ManifestName = "manifest.json";

    class Face { public string Title = ""; public ImageSource? Image; public int State; }

    record Placed(ElgatoAction Action, int Index, bool Multi);

    /// <summary>Une connexion ; les messages partent dans l'ordre.</summary>
    class Link
    {
        readonly Channel<string> queue = Channel.CreateUnbounded<string>();
        public Link(WebSocket socket) => _ = PumpAsync(socket);
        public void Send(JsonObject message) => queue.Writer.TryWrite(message.ToJsonString());
        public void Close() => queue.Writer.TryComplete();

        async Task PumpAsync(WebSocket socket)
        {
            try
            {
                await foreach (var text in queue.Reader.ReadAllAsync())
                    await socket.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch (Exception e) when (e is WebSocketException or InvalidOperationException or IOException or HttpListenerException) { }
        }
    }

    /// <summary>Plugin lancé ou fenêtre de réglages ouverte. L'identifiant est secret : il sert de clé de connexion.</summary>
    class Session
    {
        public required ElgatoPlugin Plugin;
        public readonly string Id = Store.NewId();
        public string Page = "";
        public DeckAction? Inspected;
        public Process? Process;
        public Link? Link;
        public readonly TaskCompletionSource Connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    static readonly Dictionary<string, Session> Running = new();
    static readonly Dictionary<string, Session> Inspectors = new();
    static readonly Dictionary<string, Face> Faces = new();
    static readonly Dictionary<string, Placed> Appeared = new();
    static readonly Dictionary<string, ImageSource?> Images = new();
    static Dictionary<string, Placed> onPage = new();
    static JsonObject? settings;
    static HttpListener? listener;
    static int port;

    public static List<ElgatoPlugin> All { get; private set; } = new();
    public static IEnumerable<ElgatoAction> Actions => All.SelectMany(p => p.Actions);
    public static ElgatoAction? Find(string uuid) => Actions.FirstOrDefault(a => a.Uuid == uuid);

    public static event Action<string>? Message;
    public static event Action<string>? FaceChanged;

    static string PluginsDir => Path.Combine(Store.DataDir, "elgato");
    static string SettingsPath => Path.Combine(Store.DataDir, "elgato-reglages.json");
    static readonly string AppDataElgato = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck");

    // ---- Lecture et installation ----

    public static List<string> Reload()
    {
        var errors = new List<string>();
        var found = new List<ElgatoPlugin>();
        if (Directory.Exists(PluginsDir))
            foreach (var folder in Directory.GetDirectories(PluginsDir, "*.sdPlugin"))
            {
                try { found.Add(Read(folder)); }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException)
                {
                    errors.Add($"Plugin « {Path.GetFileNameWithoutExtension(folder)} » ignoré : {e.Message}");
                }
            }
        All = found.OrderBy(p => p.Name).ToList();
        return errors;
    }

    static string Text(JsonNode? node, string name) => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";

    static ElgatoPlugin Read(string folder)
    {
        var raw = File.ReadAllText(Path.Combine(folder, ManifestName)).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (!raw.StartsWith('{')) throw new InvalidDataException("ce plugin est protégé par Elgato et ne fonctionne qu'avec leur logiciel");
        var manifest = JsonNode.Parse(raw, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!;
        var uuid = Path.GetFileNameWithoutExtension(folder);
        if (!Regex.IsMatch(uuid, @"^[A-Za-z0-9._-]{1,120}$")) throw new InvalidDataException("nom de plugin invalide");
        var code = Text(manifest, "CodePathWin");
        if (code == "") code = Text(manifest, "CodePath");
        var plugin = new ElgatoPlugin
        {
            Uuid = uuid, Folder = Path.GetFullPath(folder), CodePath = code,
            Name = Text(manifest, "Name") is { Length: > 0 } name ? name : uuid, Version = Text(manifest, "Version")
        };
        if (code == "" || Inside(plugin, code) is not { } full || !File.Exists(full))
            throw new InvalidDataException("ce plugin n'a pas de programme pour Windows");
        foreach (var item in manifest["Actions"] as JsonArray ?? new JsonArray())
        {
            // Les actions réservées aux molettes du Stream Deck + n'ont pas de sens sur une touche.
            if (item?["Controllers"] is JsonArray { Count: > 0 } kinds && !kinds.Any(k => k?.ToString() == "Keypad")) continue;
            if (Text(item, "UUID") is not { Length: > 0 } id) continue;
            var images = (item!["States"] as JsonArray)?.Select(s => Text(s, "Image")).ToArray() ?? Array.Empty<string>();
            if (images.Length == 0) images = new[] { Text(item, "Icon") };
            var inspector = Text(item, "PropertyInspectorPath");
            if (inspector == "") inspector = Text(manifest, "PropertyInspectorPath");
            var manual = item["DisableAutomaticStates"] is JsonValue flag && flag.TryGetValue<bool>(out var off) && off;
            plugin.Actions.Add(new ElgatoAction(plugin, id, Text(item, "Name") is { Length: > 0 } n ? n : id, inspector.Replace('\\', '/'), images, !manual));
        }
        if (plugin.Actions.Count == 0) throw new InvalidDataException("ce plugin n'a aucune action pour une touche");
        return plugin;
    }

    static string? Inside(ElgatoPlugin plugin, string relative)
    {
        var path = Path.GetFullPath(Path.Combine(plugin.Folder, relative));
        return path.StartsWith(plugin.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ? path : null;
    }

    public static bool IsPackage(string file)
    {
        if (Path.GetExtension(file).Equals(".streamDeckPlugin", StringComparison.OrdinalIgnoreCase)) return true;
        if (!Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            using var archive = ZipFile.OpenRead(file);
            return archive.Entries.Any(e => e.FullName.Contains(".sdPlugin/", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Décompresse et vérifie le plugin dans un dossier temporaire, sans rien lancer.</summary>
    public static ElgatoPlugin Prepare(string file, out string temp)
    {
        temp = Path.Combine(Path.GetTempPath(), "rvdeck-" + Store.NewId());
        using (var archive = ZipFile.OpenRead(file))
            if (archive.Entries.Count > 20000 || archive.Entries.Sum(e => e.Length) > 1_000_000_000)
                throw new InvalidDataException("ce plugin est trop gros");
        ZipFile.ExtractToDirectory(file, temp);
        var folder = Directory.GetDirectories(temp, "*.sdPlugin", SearchOption.AllDirectories).FirstOrDefault()
            ?? throw new InvalidDataException("ce fichier ne contient pas de plugin Stream Deck");
        return Read(folder);
    }

    /// <summary>Ce qui manque sur ce PC pour faire tourner le plugin, ou null.</summary>
    public static string? Requirement(ElgatoPlugin plugin) => Path.GetExtension(plugin.CodePath).ToLowerInvariant() switch
    {
        ".js" or ".mjs" or ".cjs" when FindNode() == null => "ce plugin a besoin de Node.js (gratuit, sur nodejs.org), qui n'est pas installé sur ce PC.",
        ".html" or ".htm" when FindEdge() == null => "ce plugin a besoin de Microsoft Edge.",
        _ => null
    };

    public static void Install(ElgatoPlugin prepared)
    {
        if (All.FirstOrDefault(p => p.Uuid.Equals(prepared.Uuid, StringComparison.OrdinalIgnoreCase)) is { } old) Remove(old);
        var target = Path.Combine(PluginsDir, prepared.Uuid + ".sdPlugin");
        foreach (var file in Directory.EnumerateFiles(prepared.Folder, "*", SearchOption.AllDirectories))
        {
            var path = Path.Combine(target, Path.GetRelativePath(prepared.Folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(file, path, true);
        }
        Images.Clear();
    }

    public static void Remove(ElgatoPlugin plugin)
    {
        if (Running.Remove(plugin.Uuid, out var session)) Kill(session);
        foreach (var context in Appeared.Where(a => a.Value.Action.Plugin == plugin).Select(a => a.Key).ToList()) Appeared.Remove(context);
        Directory.Delete(plugin.Folder, true);
    }

    static string? FindEdge() => new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
        .Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);

    static string? FindNode()
    {
        var bundled = Path.Combine(AppDataElgato, "NodeJS");
        var candidates = Directory.Exists(bundled) ? Directory.GetFiles(bundled, "node.exe", SearchOption.AllDirectories).OrderDescending() : Enumerable.Empty<string>();
        return candidates.Append(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "node.exe"))
            .Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';').Where(Path.IsPathFullyQualified).Select(d => Path.Combine(d, "node.exe")))
            .FirstOrDefault(File.Exists);
    }

    // ---- Réglages des boutons ----

    static JsonObject AllSettings
    {
        get
        {
            if (settings != null) return settings;
            try { settings = JsonNode.Parse(File.ReadAllText(SettingsPath)) as JsonObject; }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { }
            return settings ??= new JsonObject();
        }
    }

    static JsonNode Settings(string key) => AllSettings[key]?.DeepClone() ?? new JsonObject();

    static void SaveSettings(string key, JsonNode? value)
    {
        AllSettings[key] = value?.DeepClone() ?? new JsonObject();
        try
        {
            File.WriteAllText(SettingsPath + ".tmp", AllSettings.ToJsonString());
            File.Move(SettingsPath + ".tmp", SettingsPath, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Message?.Invoke("Réglages du plugin non enregistrés : " + e.Message); }
    }

    public static string CopyContext(string context)
    {
        var copy = Store.NewId();
        if (AllSettings[context] is { } value) SaveSettings(copy, value);
        return copy;
    }

    // ---- Apparence des touches ----

    static Face FaceOf(string context) => Faces.TryGetValue(context, out var face) ? face : Faces[context] = new Face();
    public static string TitleOf(DeckAction a) => Faces.TryGetValue(a.Context, out var face) ? face.Title : "";

    public static ImageSource? ImageOf(DeckAction a)
    {
        Faces.TryGetValue(a.Context, out var face);
        if (face?.Image != null) return face.Image;
        if (Find(a.Target) is not { } action) return null;
        var image = action.StateImages[Math.Clamp(face?.State ?? 0, 0, action.StateImages.Length - 1)];
        return image == "" ? null : PluginImage(action.Plugin, image);
    }

    static ImageSource? PluginImage(ElgatoPlugin plugin, string relative)
    {
        var key = plugin.Uuid + "|" + relative;
        if (Images.TryGetValue(key, out var known)) return known;
        var file = new[] { relative + "@2x.png", relative + ".png", relative + ".gif", relative + ".jpg", relative }
            .Select(r => Inside(plugin, r)).FirstOrDefault(p => p != null && File.Exists(p));
        return Images[key] = file == null || file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? null : KeyFace.LoadImage(file);
    }

    static ImageSource? DecodeImage(ElgatoPlugin plugin, string data)
    {
        if (!data.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) return data == "" ? null : PluginImage(plugin, data);
        var comma = data.IndexOf(',');
        if (comma < 0 || !data[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase) || data.StartsWith("data:image/svg", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 256;
            image.StreamSource = new MemoryStream(Convert.FromBase64String(data[(comma + 1)..]));
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is FormatException or NotSupportedException or IOException or FileFormatException or ArgumentException) { return null; }
    }

    // ---- Cycle de vie des boutons ----

    /// <summary>Indique les boutons visibles ; démarre les plugins nécessaires.</summary>
    public static void Show(IReadOnlyList<DeckButton> buttons)
    {
        onPage = new();
        for (int i = 0; i < buttons.Count; i++)
            if (buttons[i].Action == ActionKind.Elgato && buttons[i].Context != "" && Find(buttons[i].Target) is { } action)
                onPage[buttons[i].Context] = new Placed(action, i, false);
        Sync();
    }

    static void Sync()
    {
        var wanted = new Dictionary<string, Placed>(onPage);
        foreach (var inspected in Inspectors.Values.Select(i => i.Inspected!))
            if (Find(inspected.Target) is { } action) wanted.TryAdd(inspected.Context, new Placed(action, 0, false));
        foreach (var (context, placed) in Appeared.Where(a => !wanted.TryGetValue(a.Key, out var w) || w != a.Value).ToList())
        {
            Appeared.Remove(context);
            SendButton("willDisappear", context, placed);
        }
        foreach (var (context, placed) in wanted.Where(w => !Appeared.ContainsKey(w.Key)).ToList())
        {
            Appeared[context] = placed;
            try
            {
                if (Start(placed.Action.Plugin).Link != null) SendButton("willAppear", context, placed);
            }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException or HttpListenerException)
            {
                Message?.Invoke($"Plugin « {placed.Action.Plugin.Name} » : {e.Message}");
            }
        }
    }

    static JsonObject ButtonPayload(string context, Placed placed) => new()
    {
        ["settings"] = Settings(context),
        ["coordinates"] = new JsonObject { ["column"] = placed.Index % 4, ["row"] = placed.Index / 4 },
        ["controller"] = "Keypad",
        ["state"] = Faces.TryGetValue(context, out var face) ? face.State : 0,
        ["isInMultiAction"] = placed.Multi
    };

    static void SendButton(string name, string context, Placed placed)
    {
        if (!Running.TryGetValue(placed.Action.Plugin.Uuid, out var session)) return;
        session.Link?.Send(new JsonObject
        {
            ["event"] = name, ["action"] = placed.Action.Uuid, ["context"] = context, ["device"] = Device, ["payload"] = ButtonPayload(context, placed)
        });
    }

    public static async Task PressAsync(DeckAction a, CancellationToken token)
    {
        var action = Find(a.Target) ?? throw new InvalidOperationException("ce plugin Elgato n'est plus installé.");
        var session = Start(action.Plugin);
        await WaitAsync(session, token);
        var hidden = !Appeared.TryGetValue(a.Context, out var placed);
        placed ??= new Placed(action, 0, true);
        if (hidden) SendButton("willAppear", a.Context, placed);
        SendButton("keyDown", a.Context, placed);
        await Task.Delay(60, CancellationToken.None);
        SendButton("keyUp", a.Context, placed);
        if (action.StateImages.Length > 1 && action.AutoState)
        {
            var face = FaceOf(a.Context);
            face.State = (face.State + 1) % action.StateImages.Length;
            FaceChanged?.Invoke(a.Context);
        }
        if (hidden)
        {
            await Task.Delay(300, CancellationToken.None);
            SendButton("willDisappear", a.Context, placed);
        }
    }

    // ---- Lancement ----

    static JsonObject DeviceInfo() => new()
    {
        ["name"] = "RV Deck", ["type"] = 0, ["size"] = new JsonObject { ["columns"] = 4, ["rows"] = 3 }
    };

    static string Info(ElgatoPlugin plugin)
    {
        var device = DeviceInfo();
        device["id"] = Device;
        return new JsonObject
        {
            ["application"] = new JsonObject
            {
                ["font"] = "Segoe UI", ["language"] = "fr", ["platform"] = "windows",
                ["platformVersion"] = Environment.OSVersion.Version.ToString(), ["version"] = "6.5.0"
            },
            ["plugin"] = new JsonObject { ["uuid"] = plugin.Uuid, ["version"] = plugin.Version },
            ["devicePixelRatio"] = 2,
            ["colors"] = new JsonObject
            {
                ["buttonPressedBackgroundColor"] = "#303030FF", ["buttonPressedBorderColor"] = "#646464FF",
                ["buttonPressedTextColor"] = "#969696FF", ["highlightColor"] = "#FFB02EFF"
            },
            ["devices"] = new JsonArray(device)
        }.ToJsonString();
    }

    static Session Start(ElgatoPlugin plugin)
    {
        if (Running.TryGetValue(plugin.Uuid, out var existing)) return existing;
        if (Requirement(plugin) is { } missing) throw new InvalidOperationException(missing);
        Listen();
        var session = new Session { Plugin = plugin, Page = plugin.CodePath.Replace('\\', '/') };
        var code = Inside(plugin, plugin.CodePath)!;
        var info = new ProcessStartInfo { WorkingDirectory = plugin.Folder, UseShellExecute = false, CreateNoWindow = true };
        switch (Path.GetExtension(code).ToLowerInvariant())
        {
            case ".html" or ".htm":
                info = Edge(plugin.Uuid, "--headless=new", "--disable-gpu", "--mute-audio=false", Url(session));
                break;
            case ".js" or ".mjs" or ".cjs":
                info.FileName = FindNode()!;
                info.ArgumentList.Add(code);
                break;
            default:
                info.FileName = code;
                break;
        }
        if (Path.GetExtension(code).ToLowerInvariant() is not (".html" or ".htm"))
            foreach (var arg in new[] { "-port", port.ToString(), "-pluginUUID", session.Id, "-registerEvent", "registerPlugin", "-info", Info(plugin) })
                info.ArgumentList.Add(arg);
        session.Process = Process.Start(info) ?? throw new InvalidOperationException("le plugin n'a pas démarré.");
        Running[plugin.Uuid] = session;
        _ = WatchAsync(session);
        return session;
    }

    static ProcessStartInfo Edge(string profile, params string[] args)
    {
        var info = new ProcessStartInfo(FindEdge() ?? throw new InvalidOperationException("Microsoft Edge est introuvable.")) { UseShellExecute = false };
        // Un profil séparé : le plugin ne voit ni les cookies ni les comptes du navigateur de l'utilisateur.
        info.ArgumentList.Add("--user-data-dir=" + Path.Combine(Store.DataDir, "edge", profile));
        foreach (var arg in new[] { "--no-first-run", "--no-default-browser-check", "--disable-extensions", "--disable-sync" }.Concat(args)) info.ArgumentList.Add(arg);
        return info;
    }

    static string Url(Session session) =>
        $"http://127.0.0.1:{port}/{session.Id}/" + string.Join('/', session.Page.Split('/').Select(Uri.EscapeDataString));

    static async Task WatchAsync(Session session)
    {
        try { await session.Process!.WaitForExitAsync(); }
        catch (InvalidOperationException) { return; }
        await Application.Current.Dispatcher.InvokeAsync(() =>
        {
            if (!Running.TryGetValue(session.Plugin.Uuid, out var current) || current != session) return;
            Running.Remove(session.Plugin.Uuid);
            session.Connected.TrySetException(new InvalidOperationException("le plugin s'est arrêté tout seul."));
            _ = session.Connected.Task.Exception;
            Message?.Invoke($"Le plugin « {session.Plugin.Name} » s'est arrêté.");
        });
    }

    static async Task WaitAsync(Session session, CancellationToken token)
    {
        if (await Task.WhenAny(session.Connected.Task, Task.Delay(12000, token)) != session.Connected.Task)
        {
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException("le plugin ne répond pas.");
        }
        await session.Connected.Task;
    }

    static void Kill(Session session)
    {
        session.Link?.Close();
        try { session.Process?.Kill(true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
        try { session.Process?.WaitForExit(2000); } catch (InvalidOperationException) { }
    }

    public static void Stop()
    {
        var sessions = Running.Values.Concat(Inspectors.Values).ToList();
        Running.Clear();
        Inspectors.Clear();
        foreach (var session in sessions) Kill(session);
        try { listener?.Close(); } catch (ObjectDisposedException) { }
    }

    // ---- Fenêtre de réglages du plugin ----

    public static async Task OpenInspectorAsync(DeckAction a)
    {
        var action = Find(a.Target) ?? throw new InvalidOperationException("Choisis d'abord une action.");
        await WaitAsync(Start(action.Plugin), CancellationToken.None);
        var session = new Session { Plugin = action.Plugin, Page = action.InspectorPath, Inspected = a };
        Inspectors[session.Id] = session;
        Sync();
        session.Process = Process.Start(Edge("reglages", "--app=" + Url(session), "--window-size=470,680"));
    }

    static string Launcher(Session session)
    {
        var inspector = session.Inspected != null;
        var args = new List<object> { port, session.Id, inspector ? "registerPropertyInspector" : "registerPlugin", Info(session.Plugin) };
        if (inspector)
        {
            var a = session.Inspected!;
            var placed = Appeared.GetValueOrDefault(a.Context) ?? new Placed(Find(a.Target)!, 0, false);
            args.Add(new JsonObject { ["action"] = a.Target, ["context"] = a.Context, ["device"] = Device, ["payload"] = ButtonPayload(a.Context, placed) }.ToJsonString());
        }
        // Le sérialiseur échappe « < » : le texte ne peut pas refermer la balise script.
        return "<script>addEventListener('load',function(){var a=" + JsonSerializer.Serialize(args) +
            ";var f=typeof connectElgatoStreamDeckSocket==='function'?connectElgatoStreamDeckSocket:typeof connectSocket==='function'?connectSocket:null;if(f)f.apply(null,a);});</script>";
    }

    // ---- Serveur local ----

    static void Listen()
    {
        if (listener != null) return;
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        listener = server;
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                try { var request = await server.GetContextAsync(); _ = Task.Run(() => HandleAsync(request)); }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { return; }
            }
        });
    }

    static async Task<T> OnUi<T>(Func<T> action) => await Application.Current.Dispatcher.InvokeAsync(action);

    static Session? SessionById(string id) => Inspectors.GetValueOrDefault(id) ?? Running.Values.FirstOrDefault(s => s.Id == id);

    static async Task HandleAsync(HttpListenerContext request)
    {
        try
        {
            if (request.Request.IsWebSocketRequest) await TalkAsync((await request.AcceptWebSocketAsync(null)).WebSocket);
            else await ServeAsync(request);
        }
        catch (Exception e) when (e is HttpListenerException or WebSocketException or IOException or ObjectDisposedException
            or InvalidOperationException or JsonException or TaskCanceledException or UnauthorizedAccessException)
        {
            request.Response.Abort();
        }
    }

    /// <summary>Sert les pages du plugin, seulement à qui connaît l'identifiant secret.</summary>
    static async Task ServeAsync(HttpListenerContext request)
    {
        var parts = Uri.UnescapeDataString(request.Request.Url!.AbsolutePath).TrimStart('/').Split('/', 2);
        var session = await OnUi(() => SessionById(parts[0]));
        var file = session != null && parts.Length == 2 ? Inside(session.Plugin, parts[1]) : null;
        if (file == null || !File.Exists(file))
        {
            request.Response.StatusCode = 404;
            request.Response.Close();
            return;
        }
        var data = await File.ReadAllBytesAsync(file);
        if (parts[1].Equals(session!.Page, StringComparison.OrdinalIgnoreCase))
            data = data.Concat(Encoding.UTF8.GetBytes(await OnUi(() => Launcher(session)))).ToArray();
        request.Response.ContentType = Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html; charset=utf-8", ".js" or ".mjs" => "text/javascript; charset=utf-8", ".css" => "text/css; charset=utf-8",
            ".json" => "application/json; charset=utf-8", ".svg" => "image/svg+xml", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif", ".woff2" => "font/woff2", ".woff" => "font/woff", _ => "application/octet-stream"
        };
        request.Response.ContentLength64 = data.Length;
        await request.Response.OutputStream.WriteAsync(data);
        request.Response.Close();
    }

    static async Task<JsonNode?> ReceiveAsync(WebSocket socket)
    {
        using var message = new MemoryStream();
        var buffer = new byte[16384];
        while (true)
        {
            var part = await socket.ReceiveAsync(buffer, CancellationToken.None);
            if (part.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, part.Count);
            if (message.Length > 30_000_000) return null;
            if (part.EndOfMessage) return JsonNode.Parse(message.ToArray());
        }
    }

    static async Task TalkAsync(WebSocket socket)
    {
        using (socket)
        {
            // Sans l'identifiant secret, la connexion est refusée (n'importe quelle page web pourrait essayer).
            var hello = await ReceiveAsync(socket);
            var id = Text(hello, "uuid");
            var session = await OnUi(() => Register(id, socket));
            if (session == null) return;
            var link = session.Link!;
            try
            {
                while (await ReceiveAsync(socket) is { } message) await OnUi(() => { Handle(session, message); return 0; });
            }
            finally
            {
                link.Close();
                await OnUi(() => { Disconnected(session); return 0; });
            }
        }
    }

    static Session? Register(string id, WebSocket socket)
    {
        if (id == "" || SessionById(id) is not { Link: null } session) return null;
        session.Link = new Link(socket);
        session.Connected.TrySetResult();
        if (session.Inspected is { } inspected) { TellPlugin(session, "propertyInspectorDidAppear", inspected); return session; }
        session.Link.Send(new JsonObject { ["event"] = "deviceDidConnect", ["device"] = Device, ["deviceInfo"] = DeviceInfo() });
        foreach (var (context, placed) in Appeared.Where(a => a.Value.Action.Plugin.Uuid == session.Plugin.Uuid)) SendButton("willAppear", context, placed);
        return session;
    }

    static void Disconnected(Session session)
    {
        session.Link = null;
        if (session.Inspected is { } inspected)
        {
            if (!Inspectors.Remove(session.Id)) return;
            TellPlugin(session, "propertyInspectorDidDisappear", inspected);
            Sync();
        }
        else if (Running.TryGetValue(session.Plugin.Uuid, out var current) && current == session)
        {
            Running.Remove(session.Plugin.Uuid);
            Kill(session);
        }
    }

    static void TellPlugin(Session from, string name, DeckAction a, JsonNode? payload = null)
    {
        var message = new JsonObject { ["event"] = name, ["action"] = a.Target, ["context"] = a.Context, ["device"] = Device };
        if (payload != null) message["payload"] = payload.DeepClone();
        Running.GetValueOrDefault(from.Plugin.Uuid)?.Link?.Send(message);
    }

    // ---- Messages reçus ----

    static void Handle(Session session, JsonNode message)
    {
        var name = Text(message, "event");
        var payload = message["payload"];
        var fromInspector = session.Inspected != null;
        var context = fromInspector ? session.Inspected!.Context : Text(message, "context");
        var globalKey = "global:" + session.Plugin.Uuid;

        switch (name)
        {
            case "setGlobalSettings":
                SaveSettings(globalKey, payload);
                foreach (var other in Family(session).Where(s => s != session)) SendGlobal(other);
                return;
            case "getGlobalSettings": SendGlobal(session); return;
            case "openUrl":
                var url = Text(payload, "url");
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") ActionRunner.Open(url, "");
                return;
            case "sendToPlugin" when fromInspector:
                TellPlugin(session, "sendToPlugin", session.Inspected!, payload ?? new JsonObject());
                return;
        }

        // Un plugin ne peut agir que sur ses propres boutons.
        if (!Appeared.TryGetValue(context, out var placed) || placed.Action.Plugin.Uuid != session.Plugin.Uuid) return;
        switch (name)
        {
            case "setSettings":
                SaveSettings(context, payload);
                foreach (var other in Family(session).Where(s => s != session && (s.Inspected == null || s.Inspected.Context == context))) SendSettings(other);
                break;
            case "getSettings": SendSettings(session); break;
            case "setTitle": FaceOf(context).Title = Text(payload, "title"); FaceChanged?.Invoke(context); break;
            case "setImage": FaceOf(context).Image = DecodeImage(session.Plugin, Text(payload, "image")); FaceChanged?.Invoke(context); break;
            case "setState":
                if (payload?["state"] is JsonValue value && value.TryGetValue<int>(out var state) && state >= 0) FaceOf(context).State = state;
                FaceChanged?.Invoke(context);
                break;
            case "showAlert": Message?.Invoke($"{placed.Action.Name} : le plugin signale un problème. Vérifie ses réglages."); break;
            case "showOk": Message?.Invoke($"{placed.Action.Name} : c'est fait."); break;
            case "sendToPropertyInspector":
                foreach (var inspector in Inspectors.Values.Where(i => i.Inspected!.Context == context))
                    inspector.Link?.Send(new JsonObject
                    {
                        ["event"] = "sendToPropertyInspector", ["action"] = placed.Action.Uuid, ["context"] = context, ["payload"] = payload?.DeepClone() ?? new JsonObject()
                    });
                break;
        }

        void SendSettings(Session to) => to.Link?.Send(new JsonObject
        {
            ["event"] = "didReceiveSettings", ["action"] = placed.Action.Uuid, ["context"] = context, ["device"] = Device, ["payload"] = ButtonPayload(context, placed)
        });

        void SendGlobal(Session to) => to.Link?.Send(new JsonObject
        {
            ["event"] = "didReceiveGlobalSettings", ["payload"] = new JsonObject { ["settings"] = Settings(globalKey) }
        });
    }

    static IEnumerable<Session> Family(Session session) =>
        Running.Values.Concat(Inspectors.Values).Where(s => s.Plugin.Uuid == session.Plugin.Uuid).ToList();
}
