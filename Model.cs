using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RVDeck;

public enum ActionKind { None, Launch, Web, Hotkey, Text, Media, Page, Close, Volume, Brightness, Profile, Delay, Scenario, Plugin, Elgato, Mouse, Folder }

/// <summary>Une action simple : c'est aussi une étape de scénario.</summary>
public class DeckAction
{
    public ActionKind Action { get; set; }
    /// <summary>Précision écrite par l'utilisateur, par exemple à quoi sert un clic. Sans effet sur l'action.</summary>
    public string Note { get; set; } = "";
    /// <summary>Fichier, adresse, texte, commande, identifiant de page, de profil ou d'action de plugin.</summary>
    public string Target { get; set; } = "";
    public string Args { get; set; } = "";
    /// <summary>Programme choisi pour ouvrir le site ou le fichier ; vide = celui de Windows.</summary>
    public string OpenWith { get; set; } = "";
    /// <summary>Identifiant du bouton auprès d'un plugin Elgato.</summary>
    public string Context { get; set; } = "";
    /// <summary>Pourcentage (volume, luminosité) ou millisecondes (pause).</summary>
    public int Amount { get; set; }
    /// <summary>Position enregistrée de la souris, en pixels.</summary>
    public int X { get; set; }
    public int Y { get; set; }
    /// <summary>Remet la souris où elle était après l'action.</summary>
    public bool Return { get; set; }
    public bool Force { get; set; }
    /// <summary>Programme ou site : garder la taille habituelle de la fenêtre au lieu de l'agrandir.</summary>
    public bool Windowed { get; set; }
    public int Key { get; set; }
    public bool Ctrl { get; set; }
    public bool Alt { get; set; }
    public bool Shift { get; set; }
    public bool Win { get; set; }
    /// <summary>Réglages d'une action de plugin.</summary>
    public Dictionary<string, string> Values { get; set; } = new();

    public void CopyActionFrom(DeckAction other)
    {
        (Action, Target, Args, Amount, Force, Windowed) = (other.Action, other.Target, other.Args, other.Amount, other.Force, other.Windowed);
        (Key, Ctrl, Alt, Shift, Win) = (other.Key, other.Ctrl, other.Alt, other.Shift, other.Win);
        (OpenWith, Context, Note) = (other.OpenWith, other.Context, other.Note);
        (X, Y, Return) = (other.X, other.Y, other.Return);
        Values = new(other.Values);
    }

    public DeckAction CloneAction()
    {
        var copy = new DeckAction();
        copy.CopyActionFrom(this);
        return copy;
    }
}

public class DeckButton : DeckAction
{
    public string Label { get; set; } = "";
    /// <summary>Glyphe Segoe MDL2 Assets ; vide = icône automatique.</summary>
    public string Icon { get; set; } = "";
    /// <summary>Nom d'un fichier du dossier data\images.</summary>
    public string Image { get; set; } = "";
    /// <summary>L'icône ou l'image occupe toute la touche.</summary>
    public bool ImageFill { get; set; }
    public string Color { get; set; } = Store.DefaultColor;
    /// <summary>Police du nom ; vide = Segoe UI.</summary>
    public string FontName { get; set; } = "";
    public double FontSize { get; set; } = Store.DefaultFontSize;
    public string FontColor { get; set; } = Store.DefaultFontColor;
    /// <summary>Étapes du scénario.</summary>
    public List<DeckAction> Steps { get; set; } = new();

    /// <summary>Écran ouvert par un bouton « Dossier de boutons ».</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DeckPage? Folder { get; set; }

    /// <summary>Deuxième action, lancée par un double-clic. Seuls l'action, les étapes et le nom servent.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DeckButton? Double { get; set; }
    /// <summary>Troisième action, lancée par un triple-clic.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DeckButton? Triple { get; set; }

    /// <summary>Les actions du double-clic et du triple-clic, si elles existent.</summary>
    public IEnumerable<DeckButton> Extras() => new[] { Double, Triple }.OfType<DeckButton>();

    /// <summary>L'action du bouton, celles du double-clic et du triple-clic, et toutes leurs étapes.</summary>
    public IEnumerable<DeckAction> AllActions() => Steps.Prepend(this).Concat(Extras().SelectMany(e => e.AllActions()));

    [JsonIgnore] public bool IsEmpty => Action == ActionKind.None && Label == "" && Icon == "" && Image == "";

    /// <summary>Copie des réglages ; un dossier garde le même contenu. Voir Duplicate pour une copie indépendante.</summary>
    public DeckButton Clone()
    {
        var copy = (DeckButton)MemberwiseClone();
        copy.Values = new(Values);
        copy.Steps = Steps.Select(s => s.CloneAction()).ToList();
        copy.Double = Double?.Clone();
        copy.Triple = Triple?.Clone();
        return copy;
    }

    /// <summary>Copie indépendante : un plugin Elgato la voit comme un nouveau bouton.</summary>
    public DeckButton Duplicate()
    {
        var copy = Clone();
        foreach (var action in copy.AllActions())
            if (action.Context != "") action.Context = Elgato.CopyContext(action.Context);
        if (Folder != null) copy.Folder = new DeckPage { Name = Folder.Name, Buttons = Folder.Buttons.Select(b => b.Duplicate()).ToList() };
        return copy;
    }

    public void CopyStyleFrom(DeckButton other) =>
        (FontName, FontSize, FontColor) = (other.FontName, other.FontSize, other.FontColor);

    /// <summary>Ajoute une étape ; un bouton simple devient un scénario.</summary>
    public void Append(DeckAction step)
    {
        if (Action != ActionKind.Scenario)
        {
            Steps = Action == ActionKind.None ? new() : new() { CloneAction() };
            CopyActionFrom(new DeckAction { Action = ActionKind.Scenario });
        }
        Steps.Add(step);
    }
}

public class DeckPage
{
    public string Id { get; set; } = Store.NewId();
    public string Name { get; set; } = "Page";
    public List<DeckButton> Buttons { get; set; } = new();

    /// <summary>Les boutons de cette page et de tous ses dossiers.</summary>
    public IEnumerable<DeckButton> AllButtons() => Buttons.SelectMany(b => (b.Folder?.AllButtons() ?? Enumerable.Empty<DeckButton>()).Prepend(b));

    /// <summary>Cette page et tous ses dossiers.</summary>
    public IEnumerable<DeckPage> AllPages() => Buttons.SelectMany(b => b.Folder?.AllPages() ?? Enumerable.Empty<DeckPage>()).Prepend(this);
}

public class DeckProfile
{
    public string Id { get; set; } = Store.NewId();
    public string Name { get; set; } = "Profil";
    public List<DeckPage> Pages { get; set; } = new();
    public int CurrentPage { get; set; }

    /// <summary>Tous les boutons du profil, dossiers compris.</summary>
    public IEnumerable<DeckButton> AllButtons() => Pages.SelectMany(p => p.AllButtons());

    /// <summary>Copie complète : les boutons « Page » pointent vers les pages de la copie.</summary>
    public DeckProfile Duplicate(string name)
    {
        var ids = Pages.ToDictionary(p => p.Id, _ => Store.NewId());
        var copy = new DeckProfile { Name = name, CurrentPage = CurrentPage };
        foreach (var page in Pages)
        {
            copy.Pages.Add(new DeckPage { Id = ids[page.Id], Name = page.Name, Buttons = page.Buttons.Select(b => b.Duplicate()).ToList() });
        }
        foreach (var action in copy.AllButtons().SelectMany(b => b.AllActions()))
            if (action.Action == ActionKind.Page && ids.TryGetValue(action.Target, out var id)) action.Target = id;
        return copy;
    }
}

public class DeckConfig
{
    public List<DeckProfile> Profiles { get; set; } = new();
    public int CurrentProfile { get; set; }
    /// <summary>Version des réglages ; 0 = 12 boutons par page, 1 = 16, 2 = 15.</summary>
    public int Format { get; set; }
    public bool Topmost { get; set; } = true;
    public bool ShowLibrary { get; set; } = true;
    public double DeckBrightness { get; set; } = 1;
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = Store.DefaultWidth;
    public double Height { get; set; } = 590;
    /// <summary>Affichage réduit aux boutons et aux pages.</summary>
    public bool Mini { get; set; }
    public double MiniWidth { get; set; } = 422;
    public double MiniHeight { get; set; } = 316;
    /// <summary>Jour de la dernière recherche de mise à jour.</summary>
    public string LastUpdateCheck { get; set; } = "";
    /// <summary>Touches affichées sur un appareil Android branché en USB.</summary>
    public bool Tablet { get; set; }
    /// <summary>Clé secrète de l'adresse ouverte sur l'appareil.</summary>
    public string TabletKey { get; set; } = "";
    public int TabletPort { get; set; } = 47812;

    // Réglages de la version 1, convertis en profil au chargement.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<DeckPage>? Pages { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? CurrentPage { get; set; }

    [JsonIgnore] public DeckProfile Profile => Profiles[CurrentProfile];
}

public static class Store
{
    public const int ButtonsPerPage = 15;
    public const double LibraryWidth = 216, DefaultWidth = 770 + LibraryWidth;
    public const string DefaultColor = "#2A303B", DefaultFontColor = "#FFFFFF";
    public const double DefaultFontSize = 13;

    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        MaxDepth = 512, // des dossiers dans des dossiers
        Converters = { new JsonStringEnumConverter() }
    };

    public static readonly string DataDir = FindDataDir();
    public static string ImagesDir => Path.Combine(DataDir, "images");
    public static string PluginsDir => Path.Combine(DataDir, "plugins");
    static string ConfigPath => Path.Combine(DataDir, "config.json");

    public static string NewId() => Guid.NewGuid().ToString("N");

    // Les réglages restent à côté du programme ; si ce dossier est protégé, on utilise AppData.
    static string FindDataDir()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "data");
        try
        {
            Directory.CreateDirectory(local);
            var probe = Path.Combine(local, ".test");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return local;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RV Deck");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static DeckConfig Load(out string? warning)
    {
        warning = null;
        DeckConfig? config = null;
        if (File.Exists(ConfigPath))
        {
            try { config = JsonSerializer.Deserialize<DeckConfig>(File.ReadAllText(ConfigPath), Json); }
            catch (JsonException)
            {
                File.Copy(ConfigPath, ConfigPath + ".illisible", true);
                warning = "Réglages illisibles : une copie a été gardée, RV Deck repart de zéro.";
            }
        }
        config ??= CreateDefault();
        config.Profiles ??= new();
        if (config.Pages is { Count: > 0 } pages && config.Profiles.Count == 0)
        {
            File.Copy(ConfigPath, Path.Combine(DataDir, "config-v1.json"), true);
            config.Profiles.Add(new DeckProfile { Name = "Principal", Pages = pages, CurrentPage = config.CurrentPage ?? 0 });
            config.Width += LibraryWidth;
        }
        config.Pages = null;
        config.CurrentPage = null;
        if (config.Profiles.Count == 0) config.Profiles.Add(NewProfile("Principal"));
        foreach (var profile in config.Profiles) Normalize(profile);
        if (config.Format < 2) UpgradeTo15(config);
        config.CurrentProfile = Math.Clamp(config.CurrentProfile, 0, config.Profiles.Count - 1);
        config.DeckBrightness = Math.Clamp(config.DeckBrightness, 0.25, 1);
        return config;
    }

    /// <summary>Première ouverture avec 15 boutons par page ; les réglages viennent de pages de 12 (format 0) ou de 16 (format 1).</summary>
    static void UpgradeTo15(DeckConfig config)
    {
        if (File.Exists(ConfigPath)) File.Copy(ConfigPath, Path.Combine(DataDir, "config-avant-15-boutons.json"), true);
        var rows = config.Format == 0 ? 3 : 4;
        // La fenêtre gagne une colonne et garde trois rangées, pour que les touches gardent leur taille.
        (double, double) Resize(double width, double height, double aside, double above)
        {
            var key = Math.Max(0, Math.Min((width - aside) / 4, (height - above) / rows));
            return (Math.Max(width, Math.Min(System.Windows.SystemParameters.WorkArea.Width, width + key)), height - (rows - 3) * key);
        }
        (config.Width, config.Height) = Resize(config.Width, config.Height, (config.ShowLibrary ? LibraryWidth : 0) + 20, 126);
        (config.MiniWidth, config.MiniHeight) = Resize(config.MiniWidth, config.MiniHeight, 12, 60);
        var right = System.Windows.SystemParameters.VirtualScreenLeft + System.Windows.SystemParameters.VirtualScreenWidth;
        if (config.Left is double left) config.Left = Math.Max(System.Windows.SystemParameters.VirtualScreenLeft, Math.Min(left, right - (config.Mini ? config.MiniWidth : config.Width)));
        // Un scénario qui clique à des endroits précis compte sur la taille actuelle des fenêtres : on n'y touche pas.
        if (config.Format == 0)
            foreach (var button in config.Profiles.SelectMany(p => p.AllButtons()).SelectMany(b => b.Extras().Prepend(b)))
                if (button.Steps.Any(s => s.Action == ActionKind.Mouse))
                    foreach (var step in button.Steps) step.Windowed = true;
        config.Format = 2;
    }

    /// <summary>
    /// Passe une page de 4 colonnes (12 ou 16 boutons) à 5 colonnes : chaque bouton garde sa place,
    /// la quatrième rangée va dans la nouvelle colonne. Renvoie les boutons qui ne tiennent plus.
    /// </summary>
    static List<DeckButton> ToFiveColumns(DeckPage page)
    {
        var old = page.Buttons;
        page.Buttons = Enumerable.Range(0, ButtonsPerPage).Select(i => i % 5 < 4 ? old[i / 5 * 4 + i % 5] : new DeckButton()).ToList();
        var left = new List<DeckButton>();
        foreach (var button in old.Skip(12).Where(b => !b.IsEmpty))
        {
            var free = new[] { 4, 9, 14 }.Concat(Enumerable.Range(0, ButtonsPerPage)).Where(i => page.Buttons[i].IsEmpty).DefaultIfEmpty(-1).First();
            if (free >= 0) page.Buttons[free] = button; else left.Add(button);
        }
        return left;
    }

    public static void Save(DeckConfig config)
    {
        var temp = ConfigPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(config, Json));
        File.Move(temp, ConfigPath, true);
    }

    // ---- Images ----

    public static string ImagePath(string name) => Path.Combine(ImagesDir, name);

    public static string NewImageName(string extension)
    {
        Directory.CreateDirectory(ImagesDir);
        return NewId() + extension.ToLowerInvariant();
    }

    public static string ImportImage(string source)
    {
        var name = NewImageName(Path.GetExtension(source));
        File.Copy(source, ImagePath(name));
        return name;
    }

    public static IEnumerable<string> Images() => Directory.Exists(ImagesDir)
        ? new DirectoryInfo(ImagesDir).GetFiles().OrderByDescending(f => f.CreationTimeUtc).Select(f => f.Name)
        : Enumerable.Empty<string>();

    // ---- Création ----

    public static DeckPage NewPage(string name)
    {
        var page = new DeckPage { Name = name };
        Normalize(page, new());
        return page;
    }

    public static DeckProfile NewProfile(string name) => new() { Name = name, Pages = { NewPage("Accueil") } };

    public static void Normalize(DeckProfile profile)
    {
        profile.Pages ??= new();
        if (profile.Pages.Count == 0) profile.Pages.Add(NewPage("Accueil"));
        var left = new List<DeckButton>();
        foreach (var page in profile.Pages) Normalize(page, left);
        foreach (var group in left.Chunk(ButtonsPerPage))
        {
            var more = NewPage("Suite");
            for (int i = 0; i < group.Length; i++) more.Buttons[i] = group[i];
            profile.Pages.Add(more);
        }
        profile.CurrentPage = Math.Clamp(profile.CurrentPage, 0, profile.Pages.Count - 1);
    }

    /// <param name="left">Reçoit les boutons d'une ancienne page pleine de 16 qui n'ont plus de place.</param>
    static void Normalize(DeckPage page, List<DeckButton> left)
    {
        page.Buttons ??= new();
        for (int i = 0; i < page.Buttons.Count; i++)
        {
            var button = page.Buttons[i] ??= new();
            button.Steps ??= new();
            button.FontSize = Math.Clamp(button.FontSize, 8, 32);
            button.Folder = button.Action == ActionKind.Folder ? button.Folder ?? new() : null;
            if (button.Folder != null) Normalize(button.Folder, left);
            if (button.Double?.Action is ActionKind.None or ActionKind.Folder) button.Double = null;
            if (button.Triple?.Action is ActionKind.None or ActionKind.Folder) button.Triple = null;
            foreach (var extra in button.Extras())
            {
                extra.Steps ??= new();
                (extra.Double, extra.Triple, extra.Folder) = (null, null, null);
            }
            foreach (var action in button.AllActions())
            {
                action.Values ??= new();
                // En version 1, le volume faisait partie des commandes multimédias.
                if (action.Action != ActionKind.Media) continue;
                var volume = action.Target switch { "volup" => "up", "voldown" => "down", "mute" => "mute", _ => null };
                if (volume != null) (action.Action, action.Target, action.Amount) = (ActionKind.Volume, volume, 5);
            }
        }
        if (page.Buttons.Count is 12 or 16) left.AddRange(ToFiveColumns(page));
        while (page.Buttons.Count < ButtonsPerPage) page.Buttons.Add(new());
        if (page.Buttons.Count > ButtonsPerPage)
            page.Buttons.RemoveRange(ButtonsPerPage, page.Buttons.Count - ButtonsPerPage);
    }

    static DeckConfig CreateDefault()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var home = NewPage("Accueil");
        var second = NewPage("Page 2");
        DeckButton Media(string label, string command) =>
            new() { Label = label, Action = ActionKind.Media, Target = command, Color = "#6B3FA0" };
        DeckButton Volume(string label, string command) =>
            new() { Label = label, Action = ActionKind.Volume, Target = command, Amount = 5, Color = "#B4541A" };

        home.Buttons[0] = new() { Label = "Explorateur", Action = ActionKind.Launch, Target = Path.Combine(windows, "explorer.exe") };
        home.Buttons[1] = new() { Label = "Bloc-notes", Action = ActionKind.Launch, Target = Path.Combine(windows, "System32", "notepad.exe") };
        home.Buttons[2] = new() { Label = "Calculatrice", Action = ActionKind.Launch, Target = Path.Combine(windows, "System32", "calc.exe") };
        home.Buttons[3] = new() { Label = "Google", Action = ActionKind.Web, Target = "https://www.google.fr", Color = "#1F5FBF" };
        home.Buttons[5] = Media("Précédent", "prev");
        home.Buttons[6] = Media("Lecture / Pause", "play");
        home.Buttons[7] = Media("Suivant", "next");
        home.Buttons[4] = new() { Label = "Capture", Action = ActionKind.Hotkey, Key = 0x53, Shift = true, Win = true, Icon = "\uE722", Color = "#1E7F63" };
        home.Buttons[10] = Volume("Volume -", "down");
        home.Buttons[11] = Volume("Muet", "mute");
        home.Buttons[12] = Volume("Volume +", "up");
        home.Buttons[14] = new() { Label = "Page 2", Action = ActionKind.Page, Target = second.Id };
        second.Buttons[14] = new() { Label = "Accueil", Action = ActionKind.Page, Target = home.Id, Icon = "\uE80F" };
        return new DeckConfig { Format = 2, Profiles = { new DeckProfile { Name = "Principal", Pages = { home, second } } } };
    }
}
