using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace RVDeck;

public partial class MainWindow : Window, IDeck
{
    const string Hint = "Clic droit sur un bouton pour le modifier.";
    const string KeyFormat = "RVDeckKey", ActionFormat = "RVDeckAction";

    readonly DeckConfig config;
    readonly DispatcherTimer focusTimer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer statusTimer = new() { Interval = TimeSpan.FromSeconds(6) };
    readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    /// <summary>Ouvre une page quand on garde un bouton au-dessus de son onglet.</summary>
    readonly DispatcherTimer hoverTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    Action? hoverOpen;
    /// <summary>Dossiers ouverts, du premier au dernier ; vide quand on est sur une page.</summary>
    readonly List<DeckButton> path = new();
    bool fullScreen;
    readonly Tablette tablet;
    TabletteWindow? tabletWindow;
    readonly Dictionary<DeckButton, CancellationTokenSource> running = new();
    readonly bool ready;
    DeckButton? copied;
    Point dragStart;
    object? dragSource;

    DeckProfile Profile => config.Profile;
    List<DeckPage> PageList => Profile.Pages;
    DeckPage TopPage => PageList[Profile.CurrentPage];
    DeckPage CurrentPage => path.Count > 0 ? path[^1].Folder! : TopPage;
    static string FolderName(DeckButton folder) => folder.Label == "" ? "Dossier" : folder.Label;

    public MainWindow()
    {
        InitializeComponent();
        // Version à côté du nom, en haut de la fenêtre.
        ((DockPanel)ProfileButton.Parent).Children.OfType<TextBlock>().First().Inlines.Add(
            new System.Windows.Documents.Run("  " + AboutWindow.Version) { FontSize = 12, FontWeight = FontWeights.Normal, Foreground = (Brush)FindResource("Muted") });
        config = Store.Load(out var warning);
        tablet = new Tablette(this, config);
        var tabletButton = new Button { Style = (Style)FindResource("Glyph"), Content = "\uE8EA", ToolTip = "Afficher les boutons sur une tablette ou un téléphone" };
        AutomationProperties.SetName(tabletButton, "Tablette ou téléphone");
        tabletButton.Click += (_, _) => ShowTablet();
        ((StackPanel)PluginsButton.Parent).Children.Insert(1, tabletButton);
        ApplyMode();
        Topmost = config.Topmost;
        PinButton.IsChecked = config.Topmost;
        DeckLight.Value = Deck.Opacity = config.DeckBrightness;
        UpdatePin();
        PlaceWindow();

        SourceInitialized += (_, _) => Native.MakeNonActivating(this);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F11 && !(e.Key == Key.Escape && fullScreen)) return;
            e.Handled = true;
            ToggleFullScreen();
        };
        focusTimer.Tick += (_, _) => Native.TrackForeground();
        focusTimer.Start();
        statusTimer.Tick += (_, _) => { statusTimer.Stop(); ShowHint(); };
        saveTimer.Tick += (_, _) => { saveTimer.Stop(); Save(); };
        hoverTimer.Tick += (_, _) => { hoverTimer.Stop(); hoverOpen?.Invoke(); };
        Elgato.Message += Notify;
        MarcheArriere.AttachMain(this, Status, Commit, Notify);
        Elgato.FaceChanged += context =>
        {
            for (int i = 0; i < Store.ButtonsPerPage; i++)
                if (CurrentPage.Buttons[i] is { Action: ActionKind.Elgato } b && b.Context == context) Paint((Button)Deck.Children[i], i);
        };
        ShowHint();
        ReloadPlugins();
        Render();
        if (warning != null) Notify(warning);
        ready = true;
        Loaded += async (_, _) =>
        {
            if (config.Tablet) tablet.Start();
            await Task.Delay(2000);
            if (IsLoaded) await Updater.AutoCheckAsync(this, config);
        };
    }

    void PlaceWindow()
    {
        var area = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (config.Left is double left && config.Top is double top && area.Contains(new Point(left + 60, top + 20)))
        {
            Left = left;
            Top = top;
        }
        else WindowStartupLocation = WindowStartupLocation.CenterScreen;
    }

    // ---- Affichage ----

    void Render()
    {
        ProfileButton.Content = Profile.Name + "  ▾";
        Deck.Children.Clear();
        (Deck.Rows, Deck.Columns) = (3, 5);
        for (int i = 0; i < Store.ButtonsPerPage; i++) Deck.Children.Add(CreateKey(i));

        Pages.Children.Clear();
        AddPageButton.Visibility = config.Mini || path.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (path.Count > 0) ShowFolderBar();
        else for (int i = 0; i < PageList.Count; i++) Pages.Children.Add(CreateTab(i));
        var current = (FrameworkElement)Pages.Children[path.Count > 0 ? 0 : Profile.CurrentPage];
        Dispatcher.BeginInvoke(() => current.BringIntoView(), DispatcherPriority.Loaded);
        Elgato.Show(CurrentPage.Buttons);
        foreach (var button in CurrentPage.Buttons)
            if (button is { Action: ActionKind.Web, Icon: "", Image: "" }) LoadSiteIcon(button);
        tablet.Refresh();
    }

    async void LoadSiteIcon(DeckButton button)
    {
        if (!await SiteIcons.FetchAsync(button.Target)) return;
        for (int i = 0; i < Store.ButtonsPerPage; i++)
            if (CurrentPage.Buttons[i].Action == ActionKind.Web) Paint((Button)Deck.Children[i], i);
    }

    /// <summary>Lance un glisser-déposer quand la souris s'éloigne du point de départ.</summary>
    void MakeDraggable(UIElement element, Func<bool> canDrag, string format, Func<object> data)
    {
        element.PreviewMouseLeftButtonDown += (_, e) => { dragStart = e.GetPosition(this); dragSource = canDrag() ? element : null; };
        element.PreviewMouseMove += (_, e) =>
        {
            if (dragSource != element || e.LeftButton != MouseButtonState.Pressed) return;
            var move = e.GetPosition(this) - dragStart;
            if (Math.Abs(move.X) < 10 && Math.Abs(move.Y) < 10) return;
            dragSource = null;
            // La fenêtre est la source : la touche d'origine disparaît si on change de page en route.
            DragDrop.DoDragDrop(this, new DataObject(format, data()), DragDropEffects.Move | DragDropEffects.Copy);
            hoverTimer.Stop();
        };
    }

    Button CreateKey(int index)
    {
        var data = CurrentPage.Buttons[index];
        var key = new Button { Style = (Style)FindResource("DeckKey") };
        Paint(key, index);
        key.Click += async (_, _) => { if (data.IsEmpty) Edit(index); else await ClickAsync(data); };
        key.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowKeyMenu(key, index); };
        MakeDraggable(key, () => !data.IsEmpty, KeyFormat, () => CurrentPage.Id + "|" + index);
        key.DragOver += (_, e) =>
        {
            var wanted = e.Data.GetDataPresent(KeyFormat) ? DragDropEffects.Move
                : e.Data.GetDataPresent(ActionFormat) || e.Data.GetDataPresent(DataFormats.FileDrop) || DroppedUrl(e.Data) != null
                    ? DragDropEffects.Copy | DragDropEffects.Link : DragDropEffects.None;
            e.Effects = wanted & e.AllowedEffects;
            e.Handled = true;
        };
        key.Drop += (_, e) => { e.Handled = true; DropOn(key, index, e.Data); };
        return key;
    }

    void Paint(Button key, int index)
    {
        var data = CurrentPage.Buttons[index];
        if (data.IsEmpty)
        {
            key.Background = (Brush)FindResource("Panel");
            key.Content = new TextBlock
            {
                Text = "+", FontSize = 30, Foreground = (Brush)FindResource("Line"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            key.ToolTip = "Configurer ce bouton";
        }
        else
        {
            key.Background = KeyFace.ParseBrush(data.Color);
            key.Content = KeyFace.Build(data);
            var extras = new[] { ("Double-clic : ", data.Double), ("Triple-clic : ", data.Triple) }
                .Where(e => e.Item2 != null).Select(e => e.Item1 + (e.Item2!.Action == ActionKind.Scenario ? $"scénario, {e.Item2.Steps.Count} étape{(e.Item2.Steps.Count > 1 ? "s" : "")}" : Catalog.Describe(e.Item2, config)) + (e.Item2.Note == "" ? "" : $" ({e.Item2.Note})")).ToList();
            if (data.Note != "") extras.Insert(0, data.Note);
            key.ToolTip = extras.Count > 0 ? string.Join("\n", extras) : null;
        }
        var title = KeyFace.Title(data);
        tablet.Refresh();
        AutomationProperties.SetName(key, data.IsEmpty ? $"Bouton {index + 1} vide" : title == "" ? $"Bouton {index + 1}" : title);
    }

    /// <summary>Retrouve la page et la case d'origine d'un bouton glissé.</summary>
    (DeckPage Page, int Index)? DraggedKey(IDataObject data)
    {
        if (data.GetData(KeyFormat) is not string text || text.Split('|') is not [var id, var number]) return null;
        return PageList.SelectMany(p => p.AllPages()).FirstOrDefault(p => p.Id == id) is { } page && int.TryParse(number, out var index) ? (page, index) : null;
    }

    static string? DroppedUrl(IDataObject data) =>
        data.GetData(DataFormats.UnicodeText) is string text && Uri.TryCreate(text.Trim(), UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https" ? text.Trim() : null;

    void DropOn(Button key, int index, IDataObject data)
    {
        if (DraggedKey(data) is { } from)
        {
            if (from.Page == CurrentPage && from.Index == index) return;
            // Posé sur un dossier, un bouton va dedans.
            if (CurrentPage.Buttons[index] is { Folder: { } inside } folder) { MoveInto(inside, FolderName(folder), from); return; }
            var (source, target) = (from.Page.Buttons, CurrentPage.Buttons);
            (source[from.Index], target[index]) = (target[index], source[from.Index]);
            Commit();
            return;
        }

        DeckAction? action = null;
        var needsForm = false;
        if (data.GetData(ActionFormat) is string dragged) (action, needsForm) = (FromLibrary(dragged), true);
        else if (data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files) action = new() { Action = ActionKind.Launch, Target = files[0] };
        else if (DroppedUrl(data) is { } url) action = new() { Action = ActionKind.Web, Target = url };
        // Les fenêtres s'ouvrent une fois le glisser-déposer terminé.
        if (action != null) Dispatcher.BeginInvoke(() => Place(key, index, action, needsForm));
    }

    static DeckAction FromLibrary(string dragged)
    {
        var parts = dragged.Split('|', 2);
        return new DeckAction { Action = Enum.Parse<ActionKind>(parts[0]), Target = parts[1] };
    }

    /// <summary>Pose une action sur un bouton ; s'il est déjà pris, propose d'enchaîner ou de remplacer.</summary>
    void Place(Button key, int index, DeckAction action, bool needsForm)
    {
        var existing = CurrentPage.Buttons[index];
        if (existing.IsEmpty) Create();
        else if (existing.Folder != null) OpenMenu(key, ("Mettre dans le dossier", true, Inside), ("Remplacer ce bouton", true, Create));
        else if (action.Action is ActionKind.Scenario or ActionKind.Folder) OpenMenu(key, ("Remplacer ce bouton", true, Create));
        else OpenMenu(key, ("Ajouter à la suite (scénario)", true, Chain), ("Remplacer ce bouton", true, Create));

        void Inside()
        {
            OpenFolder(existing);
            var free = CurrentPage.Buttons.FindIndex(b => b.IsEmpty);
            if (free < 0) Notify("Ce dossier est plein.");
            else Place((Button)Deck.Children[free], free, action, needsForm);
        }

        void Create()
        {
            if (action.Action == ActionKind.Delay)
            {
                // Un retard ne sert qu'entre deux étapes : on ouvre un scénario qui commence par lui.
                if (StepWindow.Ask(this, action, config) is not { } delay) return;
                Edit(index, new DeckButton { Action = ActionKind.Scenario, Label = "Scénario", Color = "#A8367A", Steps = { delay } });
                return;
            }
            var button = new DeckButton { Color = Catalog.Info(action.Action)?.Color ?? Store.DefaultColor };
            button.CopyActionFrom(action);
            if (needsForm) { Edit(index, button); return; }
            if (!MayLose(existing)) return;
            button.Label = Catalog.ShortName(button, config);
            CurrentPage.Buttons[index] = button;
            Commit();
        }

        void Chain()
        {
            var step = needsForm ? StepWindow.Ask(this, action, config) : action;
            if (step == null) return;
            var button = existing.Clone();
            // Le dessin du bouton reste le même quand il devient un scénario.
            if (button.Action != ActionKind.Scenario && button.Icon == "" && button.Image == "" && button.Action != ActionKind.Launch)
                button.Icon = Catalog.Glyph(button);
            button.Append(step);
            MarcheArriere.SetChained(CurrentPage.Buttons, index, button);
            Commit();
            Notify($"« {button.Label} » enchaîne maintenant {button.Steps.Count} étapes.");
        }
    }

    void RenderLibrary()
    {
        Library.Children.Clear();
        foreach (var kind in Catalog.Kinds)
            if (kind.Kind is not (ActionKind.Plugin or ActionKind.Elgato)) AddToLibrary(kind.Name, kind.Glyph, kind.Help, kind.Kind, "");
        foreach (var plugin in Plugins.All)
        {
            Library.Children.Add(new TextBlock { Text = plugin.Name, Style = (Style)FindResource("Caption"), Margin = new Thickness(4, 12, 0, 6) });
            foreach (var action in plugin.Actions) AddToLibrary(action.Name, action.Glyph, "Plugin " + plugin.Name, ActionKind.Plugin, action.Key);
        }
        foreach (var plugin in Elgato.All)
        {
            Library.Children.Add(new TextBlock { Text = plugin.Name + " (Elgato)", Style = (Style)FindResource("Caption"), Margin = new Thickness(4, 12, 0, 6) });
            foreach (var action in plugin.Actions) AddToLibrary(action.Name, "\uEA86", "Plugin Elgato " + plugin.Name, ActionKind.Elgato, action.Uuid);
        }
        ClasserActions.Apply(Library, Store.DataDir);
    }

    void AddToLibrary(string name, string glyph, string help, ActionKind kind, string target)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Width = 164 };
        row.Children.Add(new TextBlock { Text = glyph, FontFamily = KeyFace.Glyphs, FontSize = 16, Width = 28, VerticalAlignment = VerticalAlignment.Center, Foreground = (Brush)FindResource("Accent") });
        row.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 136 });
        var item = new Button { Content = row, Style = (Style)FindResource("Flat"), Focusable = false, Padding = new Thickness(9, 8, 9, 8), Margin = new Thickness(0, 0, 4, 5), ToolTip = help };
        AutomationProperties.SetName(item, "Action : " + name);
        var data = kind + "|" + target;
        MakeDraggable(item, () => true, ActionFormat, () => data);
        // Un simple clic pose l'action sur la première case libre.
        item.Click += (_, _) =>
        {
            var free = CurrentPage.Buttons.FindIndex(b => b.IsEmpty);
            if (free < 0) Notify("Cet écran est plein : glisse l'action sur un bouton, ou crée une page ou un dossier.");
            else Place((Button)Deck.Children[free], free, FromLibrary(data), true);
        };
        Library.Children.Add(item);
    }

    Button CreateTab(int index)
    {
        var page = PageList[index];
        var tab = new Button
        {
            Content = page.Name, Focusable = false, Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(13, 7, 13, 7),
            Style = (Style)FindResource(index == Profile.CurrentPage ? "Primary" : "Flat"),
            ToolTip = "Clic droit pour renommer, déplacer ou supprimer"
        };
        AutomationProperties.SetName(tab, "Page : " + page.Name);
        tab.Click += (_, _) => GoTo(index);
        AcceptKeys(tab, page, page.Name, () => { if (index < PageList.Count) GoTo(index); });
        tab.MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            OpenMenu(tab,
                ("Renommer…", true, () => RenamePage(page)),
                ("Déplacer à gauche", index > 0, () => MovePage(index, -1)),
                ("Déplacer à droite", index < PageList.Count - 1, () => MovePage(index, 1)),
                ("Supprimer la page", PageList.Count > 1, () => DeletePage(index)));
        };
        return tab;
    }

    /// <summary>Un onglet ou « Retour » reçoit les boutons glissés ; rester dessus un instant l'ouvre.</summary>
    void AcceptKeys(Button tab, DeckPage page, string name, Action open)
    {
        tab.AllowDrop = true;
        tab.DragEnter += (_, _) => { hoverOpen = open; hoverTimer.Stop(); hoverTimer.Start(); };
        tab.DragLeave += (_, _) => hoverTimer.Stop();
        tab.DragOver += (_, e) =>
        {
            e.Effects = DraggedKey(e.Data) is { } key && key.Page != page ? DragDropEffects.Move & e.AllowedEffects : DragDropEffects.None;
            e.Handled = true;
        };
        tab.Drop += (_, e) =>
        {
            e.Handled = true;
            hoverTimer.Stop();
            if (DraggedKey(e.Data) is { } from) MoveInto(page, name, from);
        };
    }

    /// <summary>Déplace un bouton sur la première case libre d'une page ou d'un dossier.</summary>
    void MoveInto(DeckPage page, string name, (DeckPage Page, int Index) from)
    {
        var moved = from.Page.Buttons[from.Index];
        // Un dossier ne peut pas être rangé dans lui-même.
        if (from.Page == page || moved.Folder?.AllPages().Contains(page) == true) return;
        var free = page.Buttons.FindIndex(b => b.IsEmpty);
        if (free < 0) { Notify($"Plus de place dans « {name} »."); return; }
        (page.Buttons[free], from.Page.Buttons[from.Index]) = (moved, page.Buttons[free]);
        Commit();
        Notify($"Bouton déplacé dans « {name} ».");
    }

    /// <summary>Dans un dossier, la barre du bas montre « Retour » et le chemin.</summary>
    void ShowFolderBar()
    {
        var parent = path.Count > 1 ? path[^2].Folder! : TopPage;
        var parentName = path.Count > 1 ? FolderName(path[^2]) : TopPage.Name;
        var content = new StackPanel { Orientation = Orientation.Horizontal };
        content.Children.Add(new TextBlock { Text = "\uE72B", FontFamily = KeyFace.Glyphs, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        content.Children.Add(new TextBlock { Text = "Retour" });
        var back = new Button
        {
            Content = content, Focusable = false, Padding = new Thickness(13, 7, 13, 7), Style = (Style)FindResource("Primary"),
            ToolTip = $"Revenir à « {parentName} »"
        };
        AutomationProperties.SetName(back, "Retour");
        back.Click += (_, _) => CloseFolder();
        AcceptKeys(back, parent, parentName, CloseFolder);
        Pages.Children.Add(back);
        Pages.Children.Add(new TextBlock
        {
            Text = string.Join("  ›  ", path.Select(FolderName).Prepend(TopPage.Name)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0)
        });
    }

    string OpenFolder(DeckButton folder)
    {
        folder.Folder ??= Store.NewPage("Dossier");
        path.Add(folder);
        Render();
        return "";
    }

    void CloseFolder()
    {
        if (path.Count == 0) return;
        path.RemoveAt(path.Count - 1);
        Render();
    }

    /// <summary>Demande confirmation avant de perdre un dossier rempli ou un scénario.</summary>
    bool MayLose(DeckButton button)
    {
        var steps = button.Steps.Count + button.Extras().Sum(e => e.Steps.Count);
        if (steps > 0) return Confirm($"Supprimer le scénario « {button.Label} » et ses étapes ({steps}) ?");
        var count = button.Folder?.AllButtons().Count(b => !b.IsEmpty) ?? 0;
        return count == 0 || Confirm($"Le dossier « {FolderName(button)} » contient {count} bouton{(count > 1 ? "s" : "")}. Le supprimer avec son contenu ?");
    }

    void ShowKeyMenu(Button key, int index)
    {
        var data = CurrentPage.Buttons[index];
        var places = Places(index);
        OpenMenu(key, PartagerBouton.Menu(new (string, bool, Action)[]
        {
            ("Modifier…", true, () => Edit(index)),
            // Le second menu s'ouvre une fois le premier fermé.
            ("Déplacer vers…", !data.IsEmpty && places.Length > 1, () => Dispatcher.BeginInvoke(() => OpenMenu(key, places))),
            ("Copier", !data.IsEmpty, () => { copied = data.Duplicate(); Notify("Bouton copié : clic droit sur un autre bouton pour le coller."); }),
            ("Coller", copied != null, () => { if (!MayLose(data)) return; CurrentPage.Buttons[index] = copied!.Duplicate(); Commit(); }),
            ("Vider", !data.IsEmpty, () => { if (!MayLose(data)) return; CurrentPage.Buttons[index] = new(); Commit(); })
        }, this, CurrentPage, index));
    }

    /// <summary>Les pages du profil et leurs dossiers, où un bouton peut être déplacé.</summary>
    (string, bool, Action)[] Places(int index)
    {
        var source = CurrentPage;
        var moved = source.Buttons[index];
        var places = new List<(string, bool, Action)>();
        foreach (var page in PageList) Add(page, page.Name, 0);
        return places.ToArray();

        void Add(DeckPage page, string name, int depth)
        {
            if (page == moved.Folder) return; // un dossier ne va pas dans lui-même
            var note = page == source ? " (ici)" : page.Buttons.Any(b => b.IsEmpty) ? "" : " (plein)";
            places.Add((new string(' ', depth * 5) + (depth > 0 ? "›  " : "") + name + note, note == "", () => MoveInto(page, name, (source, index))));
            foreach (var button in page.Buttons)
                if (button.Folder != null) Add(button.Folder, FolderName(button), depth + 1);
        }
    }

    void OpenMenu(UIElement target, params (string Text, bool Enabled, Action Run)[] entries)
    {
        Activate(); // pour que le menu se ferme quand on clique ailleurs
        var menu = new ContextMenu { PlacementTarget = target };
        if (target == ProfileButton || target == PluginsButton) menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        foreach (var (text, enabled, run) in entries)
        {
            var item = new MenuItem { Header = text, IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    bool Confirm(string question) => MessageBox.Show(this, question, "RV Deck",
        MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;

    // ---- Boutons et pages ----

    void Commit()
    {
        Render();
        Save();
    }

    void Save()
    {
        try { Store.Save(config); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("Enregistrement impossible : " + e.Message); }
    }

    void Edit(int index, DeckButton? draft = null)
    {
        var page = CurrentPage;
        var replaced = page.Buttons[index];
        if (draft != null && !MayLose(replaced)) return;
        var button = draft ?? replaced;
        var editor = new EditWindow(button, config, draft != null || button.IsEmpty) { Owner = this, Topmost = Topmost };
        if (editor.ShowDialog() != true) return;
        var result = editor.Result;
        result.Folder = result.Action == ActionKind.Folder ? result.Folder ?? Store.NewPage("Dossier") : null;
        if (draft == null && replaced.Folder != result.Folder && !MayLose(replaced)) return;
        var isNewFolder = result.Folder != null && replaced.Folder != result.Folder;
        page.Buttons[index] = result;
        if (editor.StyleForAll)
            foreach (var other in Profile.AllButtons()) other.CopyStyleFrom(result);
        Commit();
        if (isNewFolder) Notify($"Dossier « {FolderName(result)} » créé : clique dessus pour l'ouvrir.");
    }

    void GoTo(int index)
    {
        if (index == Profile.CurrentPage && path.Count == 0) return;
        path.Clear();
        Profile.CurrentPage = index;
        Commit();
    }

    void Step(int delta) => GoTo((Profile.CurrentPage + delta + PageList.Count) % PageList.Count);

    void AddPage_Click(object sender, RoutedEventArgs e)
    {
        var name = PromptWindow.Ask(this, "Nouvelle page", "Page " + (PageList.Count + 1));
        if (name == null) return;
        path.Clear();
        PageList.Add(Store.NewPage(name));
        Profile.CurrentPage = PageList.Count - 1;
        Commit();
    }

    void RenamePage(DeckPage page)
    {
        var name = PromptWindow.Ask(this, "Renommer la page", page.Name);
        if (name == null) return;
        page.Name = name;
        Commit();
    }

    void MovePage(int index, int delta)
    {
        path.Clear();
        var current = CurrentPage;
        (PageList[index], PageList[index + delta]) = (PageList[index + delta], PageList[index]);
        Profile.CurrentPage = PageList.IndexOf(current);
        Commit();
    }

    void DeletePage(int index)
    {
        var page = PageList[index];
        if (page.Buttons.Any(b => !b.IsEmpty) && !Confirm($"Supprimer la page « {page.Name} » et tous ses boutons ?")) return;
        path.Clear();
        var current = CurrentPage;
        PageList.RemoveAt(index);
        var kept = PageList.IndexOf(current);
        Profile.CurrentPage = kept >= 0 ? kept : Math.Min(index, PageList.Count - 1);
        Commit();
    }

    // ---- Profils ----

    void Profile_Click(object sender, RoutedEventArgs e)
    {
        var entries = config.Profiles.Select((p, i) => ((i == config.CurrentProfile ? "●  " : "     ") + p.Name, true, (Action)(() => OpenProfile(i))))
            .Append(("Nouveau profil…", true, () => AddProfile("Nouveau profil", "Profil " + (config.Profiles.Count + 1), Store.NewProfile)))
            .Append(("Dupliquer ce profil…", true, () => AddProfile("Dupliquer le profil", Profile.Name + " (copie)", Profile.Duplicate)))
            .Append(("Renommer ce profil…", true, RenameProfile))
            .Append(("Exporter ce profil…", true, ExportProfile))
            .Append(("Importer un profil…", true, ImportProfile))
            .Append(("Supprimer ce profil…", config.Profiles.Count > 1, DeleteProfile));
        OpenMenu(ProfileButton, entries.ToArray());
    }

    void OpenProfile(int index)
    {
        path.Clear();
        config.CurrentProfile = index;
        Commit();
    }

    void AddProfile(string title, string suggestion, Func<string, DeckProfile> create)
    {
        var name = PromptWindow.Ask(this, title, suggestion);
        if (name == null) return;
        config.Profiles.Add(create(name));
        OpenProfile(config.Profiles.Count - 1);
    }

    void ExportProfile()
    {
        var name = string.Concat(Profile.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "Exporter le profil", FileName = name + ProfileFile.Extension, DefaultExt = ProfileFile.Extension, Filter = "Profil RV Deck|*" + ProfileFile.Extension };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            ProfileFile.Export(Profile, dialog.FileName);
            Notify($"Profil « {Profile.Name} » exporté.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("Export impossible : " + e.Message); }
    }

    void ImportProfile()
    {
        var dialog = new OpenFileDialog { Title = "Importer un profil", Filter = "Profil RV Deck|*" + ProfileFile.Extension };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var profile = ProfileFile.Import(dialog.FileName);
            config.Profiles.Add(profile);
            OpenProfile(config.Profiles.Count - 1);
            var missing = ProfileFile.MissingPlugins(profile);
            Notify($"Profil « {profile.Name} » importé." + (missing > 0 ? $" Plugins à installer pour {missing} action(s)." : ""));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Notify("Import impossible : " + e.Message);
        }
    }

    void RenameProfile()
    {
        var name = PromptWindow.Ask(this, "Renommer le profil", Profile.Name);
        if (name == null) return;
        Profile.Name = name;
        Commit();
    }

    void DeleteProfile()
    {
        if (!Confirm($"Supprimer le profil « {Profile.Name} » avec toutes ses pages ?")) return;
        config.Profiles.RemoveAt(config.CurrentProfile);
        OpenProfile(Math.Min(config.CurrentProfile, config.Profiles.Count - 1));
    }

    // ---- Plugins ----

    void ReloadPlugins()
    {
        var errors = Plugins.Reload();
        errors.AddRange(Elgato.Reload());
        RenderLibrary();
        if (errors.Count > 0) Notify(errors[0]);
    }

    void Plugins_Click(object sender, RoutedEventArgs e)
    {
        var entries = new List<(string, bool, Action)>
        {
            ("Charger un plugin…", true, LoadPlugin),
            ("Actualiser la liste", true, () => { ReloadPlugins(); Render(); }),
            ("Ouvrir le dossier des plugins", true, () =>
            {
                Directory.CreateDirectory(Store.PluginsDir);
                ActionRunner.Open(Store.PluginsDir, "");
            })
        };
        entries.AddRange(Plugins.All.Select(p => ($"Supprimer « {p.Name} »…", true, (Action)(() => RemovePlugin(p)))));
        entries.AddRange(Elgato.All.Select(p => ($"Supprimer « {p.Name} » (Elgato)…", true, (Action)(() => RemoveElgato(p)))));
        OpenMenu(PluginsButton, entries.ToArray());
    }

    void LoadPlugin()
    {
        var dialog = new OpenFileDialog { Title = "Charger un plugin", Filter = "Plugins RV Deck et Elgato|*.zip;plugin.json;*.streamDeckPlugin" };
        if (dialog.ShowDialog(this) != true) return;
        if (Elgato.IsPackage(dialog.FileName)) { LoadElgato(dialog.FileName); return; }
        PluginInfo? plugin = null;
        try
        {
            plugin = Plugins.Prepare(dialog.FileName);
            var actions = string.Join(", ", plugin.Actions.Select(a => a.Name));
            var replace = Plugins.All.Any(p => p.Id == plugin.Id) ? "\n\nIl remplacera la version déjà installée." : "";
            if (!Confirm($"Installer le plugin « {plugin.Name} » ?\nActions : {actions}{replace}\n\n" +
                "Un plugin est un programme : il a accès à ton PC. Installe-le seulement si tu fais confiance à son auteur.")) return;
            Plugins.Install(plugin);
            ReloadPlugins();
            Render();
            Notify($"Plugin « {plugin.Name} » installé : ses actions sont dans la liste de droite.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Notify("Plugin refusé : " + e.Message);
        }
        finally
        {
            try { if (plugin != null) Plugins.Discard(plugin); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    void LoadElgato(string file)
    {
        var temp = "";
        try
        {
            var plugin = Elgato.Prepare(file, out temp);
            var actions = string.Join(", ", plugin.Actions.Select(a => a.Name));
            var needs = Elgato.Requirement(plugin) is { } missing ? "\n\nAttention : " + missing : "";
            if (!Confirm($"Installer le plugin Elgato « {plugin.Name} » ?\nActions : {actions}{needs}\n\n" +
                "Un plugin est un programme : il a accès à ton PC. Installe-le seulement si tu fais confiance à son auteur.")) return;
            Elgato.Install(plugin);
            ReloadPlugins();
            Render();
            Notify($"Plugin « {plugin.Name} » installé : ses actions sont en bas de la liste de droite.");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            Notify("Plugin refusé : " + e.Message);
        }
        finally
        {
            try { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    void RemoveElgato(ElgatoPlugin plugin)
    {
        if (!Confirm($"Supprimer le plugin « {plugin.Name} » ? Ses boutons ne fonctionneront plus.")) return;
        try { Elgato.Remove(plugin); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("Suppression impossible : " + e.Message); }
        ReloadPlugins();
        Render();
    }

    void RemovePlugin(PluginInfo plugin)
    {
        if (!Confirm($"Supprimer le plugin « {plugin.Name} » ? Ses boutons ne fonctionneront plus.")) return;
        try { Plugins.Remove(plugin); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Notify("Suppression impossible : " + e.Message); }
        ReloadPlugins();
        Render();
    }

    // ---- Exécution ----

    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetDoubleClickTime();

    /// <summary>Boutons déjà cliqués qui attendent peut-être un autre clic, et le nombre de clics reçus.</summary>
    readonly Dictionary<DeckButton, (int Count, object Click)> waiting = new();

    /// <summary>Clic, double-clic ou triple-clic. Un bouton qui n'a qu'une action réagit tout de suite.</summary>
    async Task ClickAsync(DeckButton button)
    {
        var extras = button.Extras().ToList();
        if (extras.Count == 0) { await PressAsync(button); return; }
        // Un clic arrête ce qui est en cours, sans attendre.
        if (extras.Prepend(button).FirstOrDefault(running.ContainsKey) is { } active) { await PressAsync(active); return; }

        var count = waiting.TryGetValue(button, out var before) ? before.Count + 1 : 1;
        if (count < (button.Triple != null ? 3 : 2))
        {
            var click = new object();
            waiting[button] = (count, click);
            await Task.Delay((int)GetDoubleClickTime());
            if (!waiting.TryGetValue(button, out var last) || last.Click != click) return;
        }
        waiting.Remove(button);
        await PressAsync(count switch { 3 => button.Triple!, 2 => button.Double ?? button, _ => button });
    }

    async Task PressAsync(DeckButton button)
    {
        // Un second appui arrête un scénario ou un plugin en cours.
        if (running.TryGetValue(button, out var current)) { current.Cancel(); return; }
        if (button.Action == ActionKind.None) { Notify("Ce bouton n'a pas encore d'action. Clic droit, puis Modifier."); return; }

        var steps = button.Action == ActionKind.Scenario ? button.Steps : new List<DeckAction> { button };
        using var cancel = new CancellationTokenSource();
        var isLong = button.Action is ActionKind.Scenario or ActionKind.Plugin;
        if (isLong)
        {
            running[button] = cancel;
            Notify($"« {button.Label} » en cours. Appuie de nouveau pour arrêter.");
        }
        var number = 0;
        try
        {
            var message = "";
            foreach (var step in steps)
            {
                cancel.Token.ThrowIfCancellationRequested();
                number++;
                var result = step.Action switch
                {
                    ActionKind.Page => OpenPage(step.Target),
                    ActionKind.Profile => OpenProfile(step.Target),
                    ActionKind.Folder => OpenFolder(button),
                    _ => await ActionRunner.RunAsync(step, cancel.Token)
                };
                if (result != "") message = result;
            }
            if (message != "") Notify(message);
            else if (isLong) Notify($"« {button.Label} » terminé.");
        }
        catch (OperationCanceledException) { Notify($"« {button.Label} » arrêté."); }
        catch (Exception e) when (e is System.Runtime.InteropServices.ExternalException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Notify($"« {button.Label} »{(steps.Count > 1 ? $", étape {number}{(steps[number - 1].Note is { Length: > 0 } note ? $" ({note})" : "")}" : "")} : {e.Message}");
        }
        finally { running.Remove(button); }
    }

    string OpenPage(string id)
    {
        if (id == "next") Step(1);
        else if (id == "prev") Step(-1);
        else
        {
            var index = PageList.FindIndex(p => p.Id == id);
            if (index < 0) throw new InvalidOperationException("cette page n'existe plus dans ce profil.");
            GoTo(index);
        }
        return "";
    }

    string OpenProfile(string id)
    {
        var index = config.Profiles.FindIndex(p => p.Id == id);
        if (index < 0) throw new InvalidOperationException("ce profil n'existe plus.");
        OpenProfile(index);
        return "";
    }

    // ---- Fenêtre ----

    void Notify(string message)
    {
        MiniText.Text = message;
        MiniMessage.Visibility = config.Mini ? Visibility.Visible : Visibility.Collapsed;
        Status.Text = message;
        Status.ToolTip = message;
        Status.Foreground = (Brush)FindResource("Accent");
        statusTimer.Stop();
        statusTimer.Start();
        tablet.Toast(message);
    }

    // ---- Tablette ou téléphone ----

    void ShowTablet()
    {
        if (tabletWindow != null) { tabletWindow.Activate(); return; }
        tabletWindow = new TabletteWindow(this, tablet, config, Save);
        tabletWindow.Closed += (_, _) => tabletWindow = null;
        tabletWindow.Show();
    }

    public DeckPage RemotePage => CurrentPage;
    public IReadOnlyList<string> RemoteTabs => PageList.Select(p => p.Name).ToList();
    public int RemoteTab => Profile.CurrentPage;
    public string? RemotePath => path.Count == 0 ? null : string.Join("  ›  ", path.Select(FolderName).Prepend(TopPage.Name));

    /// <summary>Pendant qu'on modifie un bouton sur le PC, la tablette ne doit rien changer dessous.</summary>
    bool RemoteReady()
    {
        if (Native.IsAvailable(this)) return true;
        tablet.Toast("Ferme d'abord la fenêtre de RV Deck ouverte sur le PC.");
        return false;
    }

    public async void RemotePress(string page, int index)
    {
        if (page != CurrentPage.Id || index is < 0 or >= Store.ButtonsPerPage || CurrentPage.Buttons[index] is not { IsEmpty: false } button || !RemoteReady()) return;
        await Native.EarnForegroundAsync(this);
        await ClickAsync(button);
    }

    public void RemoteGoTo(int tab) { if (tab >= 0 && tab < PageList.Count && RemoteReady()) GoTo(tab); }
    public void RemoteStep(int delta) { if (path.Count == 0 && RemoteReady()) Step(delta); }
    public void RemoteBack() { if (RemoteReady()) CloseFolder(); }

    void ShowHint()
    {
        MiniMessage.Visibility = Visibility.Collapsed;
        Status.Text = Hint;
        Status.ToolTip = null;
        Status.Foreground = (Brush)FindResource("Muted");
    }

    void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.ClickCount == 2) ToggleFullScreen();
        else if (!fullScreen) DragMove();
    }

    // ---- Mode mini ----

    /// <summary>Affiche soit tout, soit seulement les boutons et les pages.</summary>
    void ApplyMode()
    {
        var full = config.Mini ? Visibility.Collapsed : Visibility.Visible;
        HeaderPanel.Visibility = StatusPanel.Visibility = full;
        AddPageButton.Visibility = path.Count > 0 ? Visibility.Collapsed : full;
        LibraryPanel.Visibility = config.ShowLibrary ? full : Visibility.Collapsed;
        FullButton.Visibility = config.Mini ? Visibility.Visible : Visibility.Collapsed;
        MiniMessage.Visibility = Visibility.Collapsed;
        HeaderRow.Height = new GridLength(config.Mini ? 0 : 46);
        StatusRow.Height = new GridLength(config.Mini ? 6 : 30);
        DeckBox.Margin = config.Mini ? new Thickness(6, 6, 6, 0) : new Thickness(10, 0, 10, 0);
        PagesRow.Margin = config.Mini ? new Thickness(8, 4, 4, 0) : new Thickness(16, 8, 16, 0);
        MinWidth = config.Mini ? 200 : 564;
        MinHeight = config.Mini ? 190 : 350;
        if (fullScreen) return;
        Width = Math.Max(MinWidth, config.Mini ? config.MiniWidth : config.Width);
        Height = Math.Max(MinHeight, config.Mini ? config.MiniHeight : config.Height);
    }

    void RememberSize()
    {
        var bounds = RestoreBounds;
        if (bounds.IsEmpty || fullScreen) return;
        (config.Left, config.Top) = (bounds.Left, bounds.Top);
        if (config.Mini) (config.MiniWidth, config.MiniHeight) = (bounds.Width, bounds.Height);
        else (config.Width, config.Height) = (bounds.Width, bounds.Height);
    }

    void Mini_Click(object sender, RoutedEventArgs e) => ToggleMini();

    void ToggleMini()
    {
        RememberSize();
        var right = Left + ActualWidth;
        config.Mini = !config.Mini;
        ApplyMode();
        if (fullScreen) { Save(); return; }
        // Le coin haut droit reste en place, sans sortir de l'écran en agrandissant.
        Left = Math.Max(SystemParameters.VirtualScreenLeft, right - Width);
        Top = Math.Max(SystemParameters.VirtualScreenTop, Math.Min(Top, SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - Height));
        Save();
    }

    void Screen_Click(object sender, RoutedEventArgs e) => ToggleFullScreen();

    void ToggleFullScreen()
    {
        if (!fullScreen)
        {
            RememberSize();
            if (!Native.CoverScreen(this)) { Notify("Plein écran impossible sur cet écran."); return; }
            fullScreen = true;
            Activate(); // passe devant la barre des tâches
        }
        else
        {
            fullScreen = false;
            ApplyMode();
            if (config.Left is double left && config.Top is double top) (Left, Top) = (left, top);
        }
        System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
        {
            CaptionHeight = 0, GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0),
            ResizeBorderThickness = new Thickness(fullScreen ? 0 : 6)
        });
        ScreenButton.Content = fullScreen ? "\uE923" : "\uE740";
        ScreenButton.ToolTip = fullScreen ? "Quitter le plein écran (F11 ou Échap)" : "Plein écran (F11)";
        AutomationProperties.SetName(ScreenButton, fullScreen ? "Quitter le plein écran" : "Plein écran");
    }

    void Back_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) return;
        if (e.ClickCount == 2 && config.Mini) ToggleMini();
        else if (!fullScreen) DragMove();
    }

    void Back_RightClick(object sender, MouseButtonEventArgs e)
    {
        OpenMenu((UIElement)sender,
            (fullScreen ? "Quitter le plein écran" : "Plein écran", true, ToggleFullScreen),
            (config.Mini ? "Affichage complet" : "Mode mini", true, ToggleMini),
            ("À propos…", true, ShowAbout),
            ("Fermer RV Deck", true, Close));
    }

    void About_Click(object sender, RoutedEventArgs e) => ShowAbout();
    void ShowAbout() => new AboutWindow(this).ShowDialog();

    void Deck_MouseWheel(object sender, MouseWheelEventArgs e) { if (path.Count == 0) Step(e.Delta < 0 ? 1 : -1); }

    void Pages_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        PagesScroll.ScrollToHorizontalOffset(PagesScroll.HorizontalOffset - e.Delta);
        e.Handled = true;
    }

    void DeckLight_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        Deck.Opacity = config.DeckBrightness = DeckLight.Value;
        saveTimer.Stop();
        saveTimer.Start();
    }

    void Library_Click(object sender, RoutedEventArgs e)
    {
        config.ShowLibrary = !config.ShowLibrary;
        LibraryPanel.Visibility = config.ShowLibrary ? Visibility.Visible : Visibility.Collapsed;
        // En plein écran, la largeur change au retour en fenêtre.
        if (fullScreen) config.Width += config.ShowLibrary ? Store.LibraryWidth : -Store.LibraryWidth;
        else Width = Math.Max(MinWidth, Width + (config.ShowLibrary ? Store.LibraryWidth : -Store.LibraryWidth));
        Save();
    }

    void Pin_Click(object sender, RoutedEventArgs e)
    {
        config.Topmost = Topmost = PinButton.IsChecked == true;
        UpdatePin();
        Save();
    }

    void UpdatePin() => PinButton.Foreground = (Brush)FindResource(config.Topmost ? "Accent" : "Muted");
    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosing(CancelEventArgs e)
    {
        foreach (var cancel in running.Values.ToList()) cancel.Cancel();
        RememberSize();
        tablet.Stop();
        Elgato.Stop();
        Save();
        base.OnClosing(e);
    }
}
