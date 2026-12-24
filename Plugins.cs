using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RVDeck;

public class PluginField
{
    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Default { get; set; } = "";
    /// <summary>Choix proposés ; vide = champ libre.</summary>
    public List<string> Options { get; set; } = new();
}

public class PluginAction
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Run { get; set; } = "";
    public List<string> Args { get; set; } = new();
    public List<PluginField> Fields { get; set; } = new();

    internal PluginInfo Plugin = null!;
    internal string Key => Plugin.Id + "/" + Id;
    internal string Glyph => int.TryParse(Icon, System.Globalization.NumberStyles.HexNumber, null, out var code) && code is > 0 and <= 0xFFFF
        ? ((char)code).ToString() : "\uEA86";
    public override string ToString() => Name;
}

public class PluginInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<PluginAction> Actions { get; set; } = new();
    internal string Folder = "";
}

/// <summary>Un plugin est un dossier avec un plugin.json et les scripts ou programmes qu'il lance.</summary>
public static class Plugins
{
    const string Manifest = "plugin.json";
    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    public static List<PluginInfo> All { get; private set; } = new();
    public static IEnumerable<PluginAction> Actions => All.SelectMany(p => p.Actions);
    public static PluginAction? Find(string key) => Actions.FirstOrDefault(a => a.Key == key);

    /// <returns>Les erreurs rencontrées.</returns>
    public static List<string> Reload()
    {
        var errors = new List<string>();
        var found = new List<PluginInfo>();
        if (Directory.Exists(Store.PluginsDir))
            foreach (var folder in Directory.GetDirectories(Store.PluginsDir))
            {
                try
                {
                    var plugin = Read(folder);
                    if (found.Any(p => p.Id == plugin.Id)) throw new InvalidDataException("identifiant déjà utilisé");
                    found.Add(plugin);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
                {
                    errors.Add($"Plugin « {Path.GetFileName(folder)} » ignoré : {e.Message}");
                }
            }
        All = found.OrderBy(p => p.Name).ToList();
        return errors;
    }

    static PluginInfo Read(string folder)
    {
        var plugin = JsonSerializer.Deserialize<PluginInfo>(File.ReadAllText(Path.Combine(folder, Manifest)), Json)
            ?? throw new InvalidDataException("plugin.json est vide");
        if (!Regex.IsMatch(plugin.Id ?? "", "^[a-z0-9_-]{1,40}$"))
            throw new InvalidDataException("« id » doit contenir seulement des minuscules, chiffres et tirets");
        if (string.IsNullOrWhiteSpace(plugin.Name)) plugin.Name = plugin.Id!;
        if (plugin.Actions is not { Count: > 0 }) throw new InvalidDataException("aucune action déclarée");
        plugin.Folder = Path.GetFullPath(folder);
        foreach (var action in plugin.Actions)
        {
            action.Plugin = plugin;
            action.Args ??= new();
            action.Fields ??= new();
            if (string.IsNullOrWhiteSpace(action.Id) || string.IsNullOrWhiteSpace(action.Name) || string.IsNullOrWhiteSpace(action.Run))
                throw new InvalidDataException("chaque action doit avoir « id », « name » et « run »");
            if (!File.Exists(RunPath(action))) throw new InvalidDataException($"fichier introuvable : {action.Run}");
            foreach (var field in action.Fields)
            {
                if (!Regex.IsMatch(field.Id ?? "", "^[A-Za-z0-9_]{1,40}$")) throw new InvalidDataException("« id » de champ invalide");
                if (string.IsNullOrEmpty(field.Label)) field.Label = field.Id!;
                field.Default ??= "";
                field.Options ??= new();
            }
        }
        return plugin;
    }

    static string RunPath(PluginAction action)
    {
        var path = Path.GetFullPath(Path.Combine(action.Plugin.Folder, action.Run));
        if (!path.StartsWith(action.Plugin.Folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("« run » doit désigner un fichier du plugin");
        return path;
    }

    // ---- Installation ----

    /// <summary>Lit le plugin choisi (un .zip ou un plugin.json) dans un dossier temporaire, sans rien lancer.</summary>
    public static PluginInfo Prepare(string source)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rvdeck-" + Store.NewId());
        try
        {
            if (Path.GetExtension(source).Equals(".zip", StringComparison.OrdinalIgnoreCase)) ZipFile.ExtractToDirectory(source, temp);
            else CopyFolder(Path.GetDirectoryName(source)!, temp);
            var folder = temp;
            if (!File.Exists(Path.Combine(folder, Manifest)))
                folder = Directory.GetDirectories(temp).FirstOrDefault(d => File.Exists(Path.Combine(d, Manifest)))
                    ?? throw new InvalidDataException("ce fichier ne contient pas de plugin.json");
            return Read(folder);
        }
        catch
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, true);
            throw;
        }
    }

    public static void Discard(PluginInfo prepared)
    {
        var root = prepared.Folder;
        if (!Path.GetFileName(root).StartsWith("rvdeck-")) root = Path.GetDirectoryName(root)!;
        if (Path.GetFileName(root).StartsWith("rvdeck-") && Directory.Exists(root)) Directory.Delete(root, true);
    }

    public static void Install(PluginInfo prepared)
    {
        var target = Path.Combine(Store.PluginsDir, prepared.Id);
        var existing = All.FirstOrDefault(p => p.Id == prepared.Id);
        if (existing != null) Directory.Delete(existing.Folder, true);
        if (Directory.Exists(target)) Directory.Delete(target, true);
        CopyFolder(prepared.Folder, target);
    }

    public static void Remove(PluginInfo plugin) => Directory.Delete(plugin.Folder, true);

    static void CopyFolder(string from, string to)
    {
        var files = new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories).Take(1001).ToList();
        if (files.Count > 1000 || files.Sum(f => f.Length) > 200_000_000)
            throw new InvalidDataException("ce dossier est trop gros pour un plugin : mets plugin.json dans un dossier à part");
        foreach (var file in files)
        {
            var path = Path.Combine(to, Path.GetRelativePath(from, file.FullName));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            file.CopyTo(path, true);
        }
    }

    // ---- Exécution ----

    /// <returns>Dernière ligne affichée par le plugin, montrée dans la barre du bas.</returns>
    public static async Task<string> RunAsync(DeckAction step, CancellationToken token)
    {
        var action = Find(step.Target) ?? throw new InvalidOperationException("ce plugin n'est plus installé.");
        var path = RunPath(action);
        var info = new ProcessStartInfo
        {
            WorkingDirectory = action.Plugin.Folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".ps1":
                info.FileName = "powershell.exe";
                foreach (var arg in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", path }) info.ArgumentList.Add(arg);
                break;
            case ".py": info.FileName = "python.exe"; info.ArgumentList.Add(path); break;
            case ".js": info.FileName = "node.exe"; info.ArgumentList.Add(path); break;
            case ".exe": info.FileName = path; break;
            default: throw new InvalidOperationException("un plugin peut lancer un fichier .exe, .ps1, .py ou .js.");
        }
        var values = action.Fields.ToDictionary(f => f.Id, f => step.Values.GetValueOrDefault(f.Id, f.Default));
        foreach (var arg in action.Args)
            info.ArgumentList.Add(Regex.Replace(arg, @"\{(\w+)\}", m => values.GetValueOrDefault(m.Groups[1].Value, m.Value)));
        foreach (var (id, value) in values) info.Environment["RVDECK_" + id.ToUpperInvariant()] = value;

        using var process = Process.Start(info)!;
        using var stop = token.Register(() => { try { process.Kill(true); } catch (InvalidOperationException) { } });
        var output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var error = process.StandardError.ReadToEndAsync(CancellationToken.None);
        await process.WaitForExitAsync(token);
        // Un programme laissé ouvert par le plugin peut garder la sortie ouverte : on n'attend pas indéfiniment.
        await Task.WhenAny(Task.WhenAll(output, error), Task.Delay(1000, CancellationToken.None));
        if (process.ExitCode != 0)
            throw new InvalidOperationException(error.IsCompletedSuccessfully && LastLine(error.Result) is { Length: > 0 } line
                ? line : $"le plugin a échoué (code {process.ExitCode}).");
        return output.IsCompletedSuccessfully ? LastLine(output.Result) : "";
    }

    static string LastLine(string text) =>
        text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l != "") ?? "";
}
