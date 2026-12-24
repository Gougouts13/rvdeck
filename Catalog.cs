using System.IO;

namespace RVDeck;

public record KindInfo(ActionKind Kind, string Name, string Glyph, string Color, string Help)
{
    public override string ToString() => Name;
}

public record Command(string Id, string Name, string Glyph, int Vk = 0)
{
    public override string ToString() => Name;
}

/// <summary>Liste des actions, avec leurs noms et icônes.</summary>
public static class Catalog
{
    public static readonly KindInfo[] Kinds =
    {
        new(ActionKind.Web, "Site web", "\uE774", "#1F5FBF", "Ouvre un site dans le navigateur"),
        new(ActionKind.Launch, "Programme ou dossier", "\uE8A7", Store.DefaultColor, "Ouvre une appli, un fichier ou un dossier"),
        new(ActionKind.Close, "Fermer une appli", "\uE8BB", "#A8323E", "Ferme une application"),
        new(ActionKind.Hotkey, "Raccourci clavier", "\uE765", "#1E7F63", "Envoie une combinaison de touches"),
        new(ActionKind.Text, "Texte", "\uE8D2", "#0F7490", "Écrit un texte à ta place"),
        new(ActionKind.Mouse, "Souris", "\uE962", "#0F7490", "Va à une position enregistrée de la souris, avec ou sans clic"),
        new(ActionKind.Volume, "Volume", "\uE995", "#B4541A", "Règle le son du PC"),
        new(ActionKind.Media, "Musique", "\uE768", "#6B3FA0", "Lecture, pause, morceau suivant"),
        new(ActionKind.Brightness, "Luminosité", "\uE706", "#8A6A00", "Règle la luminosité de l'écran"),
        new(ActionKind.Folder, "Dossier de boutons", "\uF12B", "#8A5A12", "Ouvre un nouvel écran de 12 boutons"),
        new(ActionKind.Page, "Page", "\uE8B7", Store.DefaultColor, "Va à une autre page"),
        new(ActionKind.Profile, "Profil", "\uE77B", "#4B4FC4", "Change de profil"),
        new(ActionKind.Scenario, "Scénario", "\uE8FD", "#A8367A", "Enchaîne plusieurs étapes"),
        new(ActionKind.Delay, "Retard", "\uE823", "#5A6475", "Attend le temps choisi avant l'étape suivante"),
        new(ActionKind.Plugin, "Plugin", "\uEA86", "#5A6475", "Action ajoutée par un plugin"),
        new(ActionKind.Elgato, "Plugin Elgato", "\uEA86", "#0B0D11", "Action d'un plugin Stream Deck"),
    };

    public static KindInfo? Info(ActionKind kind) => Kinds.FirstOrDefault(k => k.Kind == kind);

    public static readonly Command[] Media =
    {
        new("play", "Lecture / Pause", "\uE768", 0xB3), new("prev", "Précédent", "\uE892", 0xB1),
        new("next", "Suivant", "\uE893", 0xB0), new("stop", "Stop", "\uE71A", 0xB2),
    };
    public static readonly Command[] Volume =
    {
        new("up", "Augmenter de", "\uE995"), new("down", "Baisser de", "\uE993"),
        new("set", "Régler à", "\uE767"), new("mute", "Couper / remettre", "\uE74F"),
    };
    public static readonly Command[] Brightness =
    {
        new("up", "Augmenter de", "\uE706"), new("down", "Baisser de", "\uE708"), new("set", "Régler à", "\uE706"),
    };

    public static readonly Command[] Mouse =
    {
        // Affichées sur deux colonnes : gauche à gauche, droit à droite.
        new("left", "Clic gauche", "\uE962"), new("right", "Clic droit", "\uE962"),
        new("double", "Double-clic", "\uE962"), new("move", "Déplacer seulement", "\uE962"),
    };

    static Command? Find(Command[] list, string id) => list.FirstOrDefault(c => c.Id == id);
    public static Command? FindMedia(string id) => Find(Media, id);

    public static string Glyph(DeckAction a) => a.Action switch
    {
        ActionKind.Media => Find(Media, a.Target)?.Glyph,
        ActionKind.Volume => Find(Volume, a.Target)?.Glyph,
        ActionKind.Brightness => Find(Brightness, a.Target)?.Glyph,
        ActionKind.Plugin => Plugins.Find(a.Target)?.Glyph,
        _ => null
    } ?? Info(a.Action)?.Glyph ?? "";

    static string PageName(DeckConfig config, string id) => id switch
    {
        "next" => "Page suivante",
        "prev" => "Page précédente",
        _ => config.Profiles.SelectMany(p => p.Pages).FirstOrDefault(p => p.Id == id)?.Name ?? "page supprimée"
    };

    static string ProfileName(DeckConfig config, string id) =>
        config.Profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "profil supprimé";

    /// <summary>Nom court proposé pour un nouveau bouton.</summary>
    public static string ShortName(DeckAction a, DeckConfig config) => a.Action switch
    {
        ActionKind.Web => WebHost(a.Target),
        ActionKind.Launch => FileName(a.Target),
        ActionKind.Close => a.Target == "" ? "Fermer" : "Fermer " + a.Target,
        ActionKind.Hotkey => HotkeyText(a),
        ActionKind.Text => a.Target.Length > 18 ? a.Target[..18] + "…" : a.Target,
        ActionKind.Volume => a.Target switch { "up" => "Volume +", "down" => "Volume -", "mute" => "Muet", _ => $"Volume {a.Amount} %" },
        ActionKind.Brightness => a.Target switch { "up" => "Luminosité +", "down" => "Luminosité -", _ => $"Luminosité {a.Amount} %" },
        ActionKind.Mouse => $"{(a.Target == "move" ? "Souris" : Find(Mouse, a.Target)?.Name)} {a.X}, {a.Y}",
        ActionKind.Media => Find(Media, a.Target)?.Name ?? "",
        ActionKind.Page => PageName(config, a.Target),
        ActionKind.Profile => ProfileName(config, a.Target),
        ActionKind.Folder => "Dossier",
        ActionKind.Delay => a.Amount >= 60000 && a.Amount % 1000 == 0
            ? $"{a.Amount / 60000} min" + (a.Amount % 60000 == 0 ? "" : $" {a.Amount / 1000 % 60} s") : $"{a.Amount / 1000.0:0.##} s",
        ActionKind.Elgato => Elgato.Find(a.Target)?.Name ?? "plugin absent",
        ActionKind.Plugin => Plugins.Find(a.Target)?.Name ?? "plugin absent",
        _ => Info(a.Action)?.Name ?? ""
    };

    public static string Describe(DeckAction a, DeckConfig config) => $"{Info(a.Action)?.Name} : {ShortName(a, config)}";

    static string WebHost(string url)
    {
        if (!Uri.TryCreate(url.Contains("://") ? url : "https://" + url, UriKind.Absolute, out var uri)) return url;
        return uri.Host.StartsWith("www.") ? uri.Host[4..] : uri.Host;
    }

    public static string FileName(string path)
    {
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase)) return "";
        var name = Directory.Exists(path) ? Path.GetFileName(path.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(name) ? path : name;
    }

    public static string HotkeyText(DeckAction a)
    {
        var parts = new List<string>();
        if (a.Ctrl) parts.Add("Ctrl");
        if (a.Alt) parts.Add("Alt");
        if (a.Shift) parts.Add("Maj");
        if (a.Win) parts.Add("Windows");
        if (a.Key != 0) parts.Add(Native.KeyName(a.Key));
        return string.Join(" + ", parts);
    }

    public static string? Problem(DeckAction a) => a.Action switch
    {
        ActionKind.Launch when a.Target == "" => "Choisis une appli, un fichier ou un dossier.",
        ActionKind.Web when a.Target == "" => "Indique l'adresse du site.",
        ActionKind.Hotkey when HotkeyText(a) == "" => "Tape un raccourci clavier.",
        ActionKind.Text when a.Target == "" => "Indique le texte à écrire.",
        ActionKind.Page when a.Target == "" => "Choisis une page.",
        ActionKind.Profile when a.Target == "" => "Choisis un profil.",
        ActionKind.Plugin when a.Target == "" => "Choisis une action de plugin. S'il n'y en a pas, charge d'abord un plugin.",
        ActionKind.Elgato when a.Target == "" => "Choisis une action de plugin Elgato.",
        ActionKind.Volume or ActionKind.Brightness when a.Target != "mute" && a.Amount is < 0 or > 100 => "Indique un pourcentage de 0 à 100.",
        ActionKind.Delay when a.Amount is <= 0 or > 3600000 => "Indique un temps valable, 1 heure au maximum.",
        _ => null
    };
}
