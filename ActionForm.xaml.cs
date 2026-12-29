using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;

namespace RVDeck;

/// <summary>Formulaire de réglage d'une action, pour un bouton comme pour une étape de scénario.</summary>
public partial class ActionForm : UserControl
{
    record Choice(string Id, string Name) { public override string ToString() => Name; }
    record DelayChoice(int Seconds, string Name) { public override string ToString() => Name; }
    record StepRow(DeckAction Step, string Text)
    {
        public string Note => string.Join(" ", Step.Note.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        public Visibility NoteVisibility => Step.Note == "" ? Visibility.Collapsed : Visibility.Visible;
        public override string ToString() => Step.Note == "" ? Text : $"{Text}, {Note}";
    }

    readonly ObservableCollection<StepRow> steps = new();
    readonly Dictionary<string, Func<string>> fieldReaders = new();
    DeckConfig config = null!;
    Dictionary<string, string> pluginValues = new();
    string context = "";
    int key;
    bool ready;
    Point dragStart;
    StepRow? dragged;

    public event Action? Changed;
    /// <summary>Nom proposé quand on choisit une appli dans la liste.</summary>
    public event Action<string>? NameSuggested;

    readonly System.Windows.Threading.DispatcherTimer cursorTimer = new() { Interval = TimeSpan.FromMilliseconds(50) };

    readonly CheckBox fullBox = new() { Content = "Ouvrir la fenêtre en plein écran", IsChecked = true, Margin = new Thickness(0, 14, 0, 0) };

    readonly TextBox noteBox = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly TextBlock noteTitle = new() { Text = "Note (facultatif) : à quoi sert cette action ?" };
    readonly StackPanel notePanel = new() { Margin = new Thickness(0, 14, 0, 0) };

    /// <summary>Une étape avec sa note en dessous.</summary>
    static DataTemplate StepTemplate()
    {
        FrameworkElementFactory Line(string property)
        {
            var line = new FrameworkElementFactory(typeof(TextBlock));
            line.SetBinding(TextBlock.TextProperty, new Binding(property) { Mode = BindingMode.OneTime });
            line.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            return line;
        }
        var note = Line(nameof(StepRow.Note));
        note.SetBinding(VisibilityProperty, new Binding(nameof(StepRow.NoteVisibility)) { Mode = BindingMode.OneTime });
        note.SetValue(TextBlock.FontStyleProperty, FontStyles.Italic);
        note.SetValue(OpacityProperty, .75);
        note.SetValue(MarginProperty, new Thickness(14, 2, 0, 0));
        var panel = new FrameworkElementFactory(typeof(StackPanel));
        panel.AppendChild(Line(nameof(StepRow.Text)));
        panel.AppendChild(note);
        return new DataTemplate { VisualTree = panel };
    }

    public ActionForm()
    {
        InitializeComponent();
        noteTitle.Style = (Style)FindResource("Caption");
        AutomationProperties.SetName(noteBox, "Note");
        notePanel.Children.Add(noteTitle);
        notePanel.Children.Add(noteBox);
        ((StackPanel)Content).Children.Add(notePanel);
        StepList.ItemTemplate = StepTemplate();
        OpenWithPanel.Children.Add(fullBox);
        Unloaded += (_, _) => cursorTimer.Stop();
        CaptureSouris.Attach(this, cursorTimer, MousePanel, CursorText, XBox, YBox);
        MarcheArriere.Attach(this, steps, StepList, ScenarioPanel);
    }

    ActionKind Kind => (Kinds.SelectedItem as KindInfo)?.Kind ?? ActionKind.None;

    public void Load(DeckAction a, IEnumerable<DeckAction> scenario, DeckConfig config, bool isStep, bool canBeFolder = true)
    {
        this.config = config;
        List<KindInfo> Choices(bool step) => Catalog.Kinds.Where(k => (step ? k.Kind is not (ActionKind.Scenario or ActionKind.Folder) : k.Kind != ActionKind.Delay && (canBeFolder || k.Kind != ActionKind.Folder))
            && (k.Kind != ActionKind.Elgato || Elgato.All.Count > 0 || a.Action == ActionKind.Elgato)).ToList();
        Kinds.ItemsSource = Choices(isStep);
        StepKinds.ItemsSource = Choices(true);
        Kinds.SelectedItem = Catalog.Info(a.Action);
        MediaList.ItemsSource = Catalog.Media;
        PageList.ItemsSource = config.Profile.Pages.Select(p => new Choice(p.Id, p.Name))
            .Append(new("next", "Page suivante")).Append(new("prev", "Page précédente")).ToList();
        ProfileList.ItemsSource = config.Profiles.Select(p => new Choice(p.Id, p.Name)).ToList();
        PluginList.ItemsSource = Plugins.Actions.ToList();
        NoPlugin.Visibility = Plugins.All.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ElgatoList.ItemsSource = Elgato.Actions.ToList();
        NoElgato.Visibility = Elgato.All.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DelayPresets.ItemsSource = new DelayChoice[] { new(1, "1 s"), new(2, "2 s"), new(5, "5 s"), new(10, "10 s"), new(30, "30 s"), new(60, "1 min"), new(300, "5 min") };
        StepList.ItemsSource = steps;
        foreach (var step in scenario) steps.Add(Row(step));
        ShowLevels(a);
        MediaList.SelectedIndex = 0;
        MouseList.ItemsSource = Catalog.Mouse;
        MouseList.SelectedIndex = 0;
        ShowDelay(a.Action == ActionKind.Delay && a.Amount > 0 ? a.Amount : 1000);
        noteBox.Text = a.Note;
        if (isStep)
        {
            // Dans une étape, la note vient en premier : elle s'affiche dans la liste du scénario.
            var root = (StackPanel)Content;
            root.Children.Remove(notePanel);
            root.Children.Insert(1, notePanel);
        }
        OpenWithBox.Text = a.OpenWith;
        fullBox.IsChecked = !a.Windowed;
        context = a.Context;

        switch (a.Action)
        {
            case ActionKind.Launch: PathBox.Text = a.Target; ArgsBox.Text = a.Args; break;
            case ActionKind.Web: UrlBox.Text = a.Target; break;
            case ActionKind.Close: CloseBox.Text = a.Target; ForceBox.IsChecked = a.Force; break;
            case ActionKind.Text: TypedBox.Text = a.Target; break;
            case ActionKind.Media: MediaList.SelectedItem = Catalog.FindMedia(a.Target) ?? Catalog.Media[0]; break;
            case ActionKind.Mouse when a.Target != "":
                MouseList.SelectedItem = Catalog.Mouse.FirstOrDefault(c => c.Id == a.Target);
                (XBox.Text, YBox.Text, ReturnBox.IsChecked) = (a.X.ToString(), a.Y.ToString(), a.Return);
                break;
            case ActionKind.Page: Select(PageList, a.Target); break;
            case ActionKind.Profile: Select(ProfileList, a.Target); break;
            case ActionKind.Elgato: ElgatoList.SelectedItem = Elgato.Find(a.Target); break;
            case ActionKind.Plugin: pluginValues = new(a.Values); PluginList.SelectedItem = Plugins.Find(a.Target); break;
        }
        key = a.Key;
        (CtrlBox.IsChecked, AltBox.IsChecked, ShiftBox.IsChecked, WinBox.IsChecked) = (a.Ctrl, a.Alt, a.Shift, a.Win);
        ShowHotkey();
        ready = true;
        ShowPanel();
    }

    static void Select(ListBox list, string id) => list.SelectedItem = list.Items.Cast<Choice>().FirstOrDefault(c => c.Id == id);

    public DeckAction Read()
    {
        var a = new DeckAction { Action = Kind, Note = noteBox.Text.Trim() };
        if (Kind is ActionKind.Launch or ActionKind.Web) a.OpenWith = OpenWithBox.Text.Trim().Trim('"');
        a.Windowed = Kind is ActionKind.Launch or ActionKind.Web && fullBox.IsChecked != true;
        switch (Kind)
        {
            case ActionKind.Launch: a.Target = PathBox.Text.Trim().Trim('"'); a.Args = ArgsBox.Text.Trim(); break;
            case ActionKind.Web: a.Target = UrlBox.Text.Trim(); break;
            case ActionKind.Close:
                a.Target = CloseBox.Text.Trim();
                if (a.Target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a.Target = a.Target[..^4];
                a.Force = ForceBox.IsChecked == true;
                break;
            case ActionKind.Text: a.Target = TypedBox.Text; break;
            case ActionKind.Volume or ActionKind.Brightness:
                a.Target = (LevelList.SelectedItem as Command)?.Id ?? "up";
                a.Amount = (int)AmountSlider.Value;
                break;
            case ActionKind.Media: a.Target = (MediaList.SelectedItem as Command)?.Id ?? "play"; break;
            case ActionKind.Mouse:
                a.Target = (MouseList.SelectedItem as Command)?.Id ?? "left";
                int.TryParse(XBox.Text, out var x);
                int.TryParse(YBox.Text, out var y);
                (a.X, a.Y, a.Return) = (x, y, ReturnBox.IsChecked == true);
                break;
            case ActionKind.Page: a.Target = (PageList.SelectedItem as Choice)?.Id ?? ""; break;
            case ActionKind.Profile: a.Target = (ProfileList.SelectedItem as Choice)?.Id ?? ""; break;
            case ActionKind.Delay:
                static string Number(TextBox box) => box.Text.Trim() == "" ? "0" : box.Text.Trim().Replace(',', '.');
                var valid = int.TryParse(Number(MinutesBox), out var minutes)
                    & double.TryParse(Number(DelayBox), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds);
                var total = minutes * 60 + seconds;
                a.Amount = valid && minutes >= 0 && seconds >= 0 && total is > 0 and <= 3600 ? (int)Math.Round(total * 1000) : -1;
                break;
            case ActionKind.Elgato:
                a.Target = (ElgatoList.SelectedItem as ElgatoAction)?.Uuid ?? "";
                a.Context = context;
                break;
            case ActionKind.Hotkey:
                (a.Key, a.Ctrl, a.Alt, a.Shift, a.Win) =
                    (key, CtrlBox.IsChecked == true, AltBox.IsChecked == true, ShiftBox.IsChecked == true, WinBox.IsChecked == true);
                break;
            case ActionKind.Plugin:
                a.Target = (PluginList.SelectedItem as PluginAction)?.Key ?? "";
                a.Values = fieldReaders.ToDictionary(f => f.Key, f => f.Value());
                break;
        }
        return a;
    }

    public List<DeckAction> ReadSteps() => Kind == ActionKind.Scenario ? steps.Select(s => s.Step).ToList() : new();

    public string? Problem() => Kind switch
    {
        ActionKind.None => "Choisis une action.",
        ActionKind.Scenario when steps.Count == 0 => "Ajoute au moins une étape.",
        ActionKind.Mouse when !int.TryParse(XBox.Text, out _) || !int.TryParse(YBox.Text, out _) => "Enregistre une position avec le bouton ou F8, ou écris X et Y.",
        _ => Catalog.Problem(Read())
    };

    // ---- Affichage ----

    void Kind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        ShowLevels(new DeckAction());
        ShowPanel();
        Changed?.Invoke();
    }

    void ShowPanel()
    {
        noteTitle.Text = Kind == ActionKind.Scenario ? "Note (facultatif) : à quoi sert ce scénario ?" : "Note (facultatif) : à quoi sert cette action ?";
        // Dans un scénario, on ne change plus d'action par mégarde : les actions s'ajoutent comme étapes.
        Kinds.Visibility = Kind == ActionKind.Scenario ? Visibility.Collapsed : Visibility.Visible;
        foreach (var (panel, kind) in new (UIElement, ActionKind)[]
        {
            (LaunchPanel, ActionKind.Launch), (WebPanel, ActionKind.Web), (ClosePanel, ActionKind.Close), (HotkeyPanel, ActionKind.Hotkey),
            (TextPanel, ActionKind.Text), (MediaList, ActionKind.Media), (PageList, ActionKind.Page), (FolderPanel, ActionKind.Folder), (ProfileList, ActionKind.Profile),
            (MousePanel, ActionKind.Mouse), (DelayPanel, ActionKind.Delay), (ElgatoPanel, ActionKind.Elgato), (ScenarioPanel, ActionKind.Scenario), (PluginPanel, ActionKind.Plugin)
        }) panel.Visibility = kind == Kind ? Visibility.Visible : Visibility.Collapsed;
        OpenWithPanel.Visibility = Kind is ActionKind.Launch or ActionKind.Web ? Visibility.Visible : Visibility.Collapsed;
        ShowElgatoSettings();
        cursorTimer.IsEnabled = Kind == ActionKind.Mouse;
        LevelPanel.Visibility = Kind is ActionKind.Volume or ActionKind.Brightness ? Visibility.Visible : Visibility.Collapsed;
        if (Kind == ActionKind.Close && OpenApps.ItemsSource == null)
            OpenApps.ItemsSource = Native.AppWindows().Select(w => w.Name).Distinct().Order().ToList();
    }

    void ShowLevels(DeckAction a)
    {
        var list = Kind == ActionKind.Brightness ? Catalog.Brightness : Catalog.Volume;
        LevelList.ItemsSource = list;
        LevelList.SelectedItem = list.FirstOrDefault(c => c.Id == a.Target) ?? list[0];
        AmountSlider.Value = a.Target == "" ? 10 : a.Amount;
        ShowAmount();
    }

    void ShowAmount()
    {
        AmountText.Text = $"{AmountSlider.Value:0} %";
        AmountRow.Visibility = (LevelList.SelectedItem as Command)?.Id == "mute" ? Visibility.Collapsed : Visibility.Visible;
    }

    void Notify() { if (ready) Changed?.Invoke(); }
    void Edited(object sender, TextChangedEventArgs e) => Notify();
    void List_Changed(object sender, SelectionChangedEventArgs e) => Notify();
    void Level_Changed(object sender, SelectionChangedEventArgs e) { ShowAmount(); Notify(); }
    void Amount_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) { if (AmountText != null) ShowAmount(); }
    void OpenApp_Changed(object sender, SelectionChangedEventArgs e) { if (OpenApps.SelectedItem is string name) CloseBox.Text = name; }

    // ---- Raccourci clavier ----

    void KeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var pressed = e.Key switch
        {
            Key.System => e.SystemKey,
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.DeadCharProcessed => e.DeadCharProcessedKey,
            _ => e.Key
        };
        if (pressed is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.None) return;
        var modifiers = Keyboard.Modifiers;
        CtrlBox.IsChecked = modifiers.HasFlag(ModifierKeys.Control);
        AltBox.IsChecked = modifiers.HasFlag(ModifierKeys.Alt);
        ShiftBox.IsChecked = modifiers.HasFlag(ModifierKeys.Shift);
        key = KeyInterop.VirtualKeyFromKey(pressed);
        ShowHotkey();
    }

    void Modifier_Click(object sender, RoutedEventArgs e) => ShowHotkey();

    void ShowHotkey() => KeyBox.Text = Catalog.HotkeyText(new DeckAction
    {
        Key = key, Ctrl = CtrlBox.IsChecked == true, Alt = AltBox.IsChecked == true,
        Shift = ShiftBox.IsChecked == true, Win = WinBox.IsChecked == true
    });

    // ---- Retard ----

    void ShowDelay(int milliseconds)
    {
        var minutes = milliseconds / 60000;
        MinutesBox.Text = minutes.ToString();
        DelayBox.Text = ((milliseconds - minutes * 60000) / 1000.0).ToString("0.##", CultureInfo.CurrentCulture);
    }

    void DelayPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DelayPresets.SelectedItem is DelayChoice choice) ShowDelay(choice.Seconds * 1000);
    }

    // ---- Plugin Elgato ----

    void Elgato_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready) return;
        // Une autre action est un autre bouton pour le plugin : elle a ses propres réglages.
        context = Store.NewId();
        ShowElgatoSettings();
        Notify();
    }

    void ShowElgatoSettings()
    {
        if (context == "" && Kind == ActionKind.Elgato) context = Store.NewId();
        ElgatoSettings.Visibility = ElgatoHelp.Visibility =
            ElgatoList.SelectedItem is ElgatoAction { InspectorPath: not "" } ? Visibility.Visible : Visibility.Collapsed;
    }

    async void ElgatoSettings_Click(object sender, RoutedEventArgs e)
    {
        try { await Elgato.OpenInspectorAsync(Read()); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException)
        {
            MessageBox.Show(Window.GetWindow(this)!, ex.Message, "RV Deck", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ---- Programmes ----

    void PickOpenWith_Click(object sender, RoutedEventArgs e)
    {
        var picker = new AppPicker(Window.GetWindow(this)!, true) { Title = "Ouvrir avec" };
        if (picker.ShowDialog() == true) OpenWithBox.Text = picker.Result!.Target;
    }

    void BrowseOpenWith_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Choisir le programme", Filter = "Programmes|*.exe" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) OpenWithBox.Text = dialog.FileName;
    }

    void SetPath(string path, string name)
    {
        PathBox.Text = path;
        NameSuggested?.Invoke(name);
    }

    void PickApp_Click(object sender, RoutedEventArgs e)
    {
        var picker = new AppPicker(Window.GetWindow(this)!);
        if (picker.ShowDialog() == true) SetPath(picker.Result!.Target, picker.Result.Name);
    }

    void BrowseFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choisir un programme ou un fichier",
            Filter = "Tous les fichiers|*.*|Programmes et raccourcis|*.exe;*.lnk;*.bat;*.cmd;*.url",
            DereferenceLinks = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SetPath(dialog.FileName, Catalog.FileName(dialog.FileName));
    }

    void BrowseFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Choisir un dossier" };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SetPath(dialog.FolderName, Catalog.FileName(dialog.FolderName));
    }

    // ---- Scénario ----

    StepRow Row(DeckAction step) => new(step, Catalog.Describe(step, config));

    void StepKind_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (StepKinds.SelectedItem is not KindInfo kind) return;
        // La fenêtre s'ouvre une fois le clic terminé.
        Dispatcher.BeginInvoke(() =>
        {
            StepKinds.SelectedItem = null;
            if (StepWindow.Ask(Window.GetWindow(this)!, new DeckAction { Action = kind.Kind }, config) is not { } step) return;
            steps.Add(Row(step));
            StepList.SelectedIndex = steps.Count - 1;
            StepList.ScrollIntoView(StepList.SelectedItem);
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void LeaveScenario_Click(object sender, RoutedEventArgs e)
    {
        if (steps.Count > 0 && MessageBox.Show(Window.GetWindow(this)!, $"Quitter le scénario ? Ses étapes ({steps.Count}) seront perdues.", "RV Deck",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        steps.Clear();
        Kinds.SelectedItem = null;
    }

    void EditStep_Click(object sender, RoutedEventArgs e)
    {
        var index = StepList.SelectedIndex;
        if (index < 0 || StepWindow.Ask(Window.GetWindow(this)!, steps[index].Step, config) is not { } step) return;
        steps[index] = Row(step);
        StepList.SelectedIndex = index;
    }

    void MoveStep(int from, int to)
    {
        if (from < 0 || to < 0 || to >= steps.Count || from == to) return;
        steps.Move(from, to);
        StepList.SelectedIndex = to;
    }

    void Up_Click(object sender, RoutedEventArgs e) => MoveStep(StepList.SelectedIndex, StepList.SelectedIndex - 1);
    void Down_Click(object sender, RoutedEventArgs e) => MoveStep(StepList.SelectedIndex, StepList.SelectedIndex + 1);
    void RemoveStep_Click(object sender, RoutedEventArgs e) { if (StepList.SelectedIndex >= 0) steps.RemoveAt(StepList.SelectedIndex); }

    static StepRow? RowAt(object source) => (ItemsControl.ContainerFromElement(null, (DependencyObject)source) as ListBoxItem)?.Content as StepRow;

    void Step_MouseDown(object sender, MouseButtonEventArgs e)
    {
        dragStart = e.GetPosition(this);
        dragged = RowAt(e.OriginalSource);
    }

    void Step_MouseMove(object sender, MouseEventArgs e)
    {
        if (dragged == null || e.LeftButton != MouseButtonState.Pressed || Math.Abs(e.GetPosition(this).Y - dragStart.Y) < 6) return;
        var row = dragged;
        dragged = null;
        DragDrop.DoDragDrop(StepList, new DataObject("RVDeckStep", steps.IndexOf(row)), DragDropEffects.Move);
    }

    void Step_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData("RVDeckStep") is not int from) return;
        MoveStep(from, RowAt(e.OriginalSource) is { } row ? steps.IndexOf(row) : steps.Count - 1);
    }

    // ---- Plugins ----

    void Plugin_Changed(object sender, SelectionChangedEventArgs e)
    {
        PluginFields.Children.Clear();
        fieldReaders.Clear();
        if (PluginList.SelectedItem is not PluginAction action) return;
        foreach (var field in action.Fields)
        {
            var value = pluginValues.GetValueOrDefault(field.Id, field.Default);
            PluginFields.Children.Add(new TextBlock { Text = field.Label, Style = (Style)FindResource("Caption"), Margin = new Thickness(0, 8, 0, 6) });
            if (field.Options.Count > 0)
            {
                var list = new ListBox { ItemsSource = field.Options, SelectedItem = value, Style = (Style)FindResource("Chips") };
                AutomationProperties.SetName(list, field.Label);
                PluginFields.Children.Add(list);
                fieldReaders[field.Id] = () => list.SelectedItem as string ?? field.Default;
            }
            else
            {
                var box = new TextBox { Text = value };
                AutomationProperties.SetName(box, field.Label);
                PluginFields.Children.Add(box);
                fieldReaders[field.Id] = () => box.Text;
            }
        }
        Notify();
    }
}
