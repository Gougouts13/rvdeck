using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace RVDeck;

public partial class EditWindow : Window
{
    /// <summary>Un symbole intégré ou une image personnelle.</summary>
    // Une classe et non un record : l'image chargée après coup changerait l'identité du choix,
    // et la liste ne saurait plus désélectionner l'ancienne icône.
    sealed class IconChoice(string glyph, string image) : System.ComponentModel.INotifyPropertyChanged
    {
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
        bool asked;
        public string Glyph => glyph;
        public string Image => image;
        ImageSource? picture;
        public ImageSource? Picture
        {
            get
            {
                if (asked || Image == "") return picture;
                asked = true;
                var path = Store.ImagePath(Image);
                if (GifAnime.IsGif(path)) LoadGif(path); else picture = KeyFace.LoadImage(path);
                return picture;
            }
        }

        async void LoadGif(string path)
        {
            picture = await GifAnime.ThumbnailAsync(path);
            PropertyChanged?.Invoke(this, new(nameof(Picture)));
        }
    }

    const string ActionTab = "Action", DoubleTab = "Double-clic", TripleTab = "Triple-clic", StyleTab = "Personnalisation", BaseFont = "Segoe UI";

    readonly DeckConfig config;
    readonly bool isNew, ready;
    readonly DeckButton draft;
    /// <summary>Étapes déjà enregistrées, pour savoir s'il y en a de nouvelles à la fermeture.</summary>
    readonly string savedSteps;

    /// <summary>Onglet « Double-clic » ou « Triple-clic » : une action de plus, facultative.</summary>
    sealed class Extra
    {
        public readonly string Tab;
        public readonly ActionForm Form = new() { Margin = new Thickness(0, 14, 0, 0) };
        public readonly CheckBox Box = new();
        public readonly ScrollViewer Section = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
        public Extra(string tab) => Tab = tab;

        public List<DeckAction> Steps => Box.IsChecked == true ? Form.ReadSteps() : new();
        public string? Problem => Box.IsChecked == true && Form.Problem() is { } problem ? $"{Tab} : {problem}" : null;

        public DeckButton? Read(string label)
        {
            if (Box.IsChecked != true) return null;
            var button = new DeckButton { Label = $"{label} ({Tab.ToLowerInvariant()})", Steps = Form.ReadSteps() };
            button.CopyActionFrom(Form.Read());
            return button;
        }
    }

    readonly Extra twice = new(DoubleTab), thrice = new(TripleTab);
    Extra[] Extras => new[] { twice, thrice };

    public DeckButton Result => draft;
    /// <summary>La police, la taille et la couleur doivent être copiées sur tout le profil.</summary>
    public bool StyleForAll => StyleAllBox.IsChecked == true;

    public EditWindow(DeckButton button, DeckConfig config, bool isNew)
    {
        InitializeComponent();
        Native.DarkTitle(this);
        Native.KeepOnScreen(this);
        savedSteps = Text(isNew ? new() : button.Steps.Concat(button.Extras().SelectMany(e => e.Steps)).ToList());
        this.config = config;
        this.isNew = isNew;
        draft = button.Clone();
        MaxHeight = SystemParameters.WorkArea.Height;

        LabelBox.Text = draft.Label;
        Colors.Value = draft.Color;
        FillBox.IsChecked = draft.ImageFill;
        LoadIcons();
        // Un bouton sans action propose directement la plus courante.
        if (draft.Action == ActionKind.None) draft.Action = ActionKind.Launch;
        Form.Load(draft, draft.Steps, config, false);
        LoadExtra(twice, draft.Double);
        LoadExtra(thrice, draft.Triple);

        Sections.ItemsSource = new[] { ActionTab, DoubleTab, TripleTab, StyleTab };
        Sections.SelectedIndex = 0;
        Fonts.ItemsSource = System.Windows.Media.Fonts.SystemFontFamilies.Select(f => f.Source).Distinct().Order(StringComparer.CurrentCultureIgnoreCase).ToList();
        Fonts.SelectedItem = draft.FontName == "" ? BaseFont : draft.FontName;
        SizeSlider.Value = draft.FontSize;
        SizeText.Text = draft.FontSize.ToString("0");
        TextColors.Value = draft.FontColor;
        TextColors.ColorChanged += () => { draft.FontColor = TextColors.Value; Refresh(); };
        Colors.ColorChanged += () => { draft.Color = Colors.Value; Refresh(); };
        Form.Changed += Refresh;
        Form.NameSuggested += name => { if (LabelBox.Text.Trim() == "") LabelBox.Text = name; };
        ready = true;
        Refresh();
        Loaded += (_, _) => { Activate(); LabelBox.Focus(); LabelBox.SelectAll(); };
    }

    void LoadExtra(Extra extra, DeckButton? saved)
    {
        var button = saved ?? new DeckButton { Action = ActionKind.Launch };
        extra.Form.Load(button, button.Steps, config, false, canBeFolder: false);
        extra.Form.Changed += () => Error.Text = "";
        extra.Box.Content = $"Lancer une autre action avec un {extra.Tab.ToLowerInvariant()}";
        extra.Box.IsChecked = saved != null;
        void Show() => extra.Form.Visibility = extra.Box.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        extra.Box.Click += (_, _) => { Error.Text = ""; Show(); };
        Show();
        var help = new TextBlock
        {
            Text = extra == twice
                ? "Un simple clic lance l'action de l'onglet « Action », après un court instant : RV Deck attend de voir si tu cliques encore."
                : "Avec un triple-clic, le simple clic et le double-clic attendent un court instant, au cas où tu cliques encore.",
            Style = (Style)FindResource("Caption"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0)
        };
        extra.Section.Content = new StackPanel { Children = { extra.Box, help, extra.Form } };
        ((Grid)ActionSection.Parent).Children.Add(extra.Section);
    }

    /// <summary>Toutes les étapes : simple clic, double-clic et triple-clic.</summary>
    List<DeckAction> ReadSteps() => Form.ReadSteps().Concat(Extras.SelectMany(e => e.Steps)).ToList();

    void LoadIcons()
    {
        var choices = Store.Images().Select(i => new IconChoice("", i)).Concat(KeyFace.Icons.Select(g => new IconChoice(g, ""))).ToList();
        Icons.ItemsSource = choices;
        Icons.SelectedItem = draft.Image != "" ? choices.FirstOrDefault(c => c.Image == draft.Image)
            : draft.Icon != "" ? choices.FirstOrDefault(c => c.Glyph == draft.Icon) : null;
    }

    void Refresh()
    {
        if (!ready) return;
        Error.Text = "";
        draft.Label = LabelBox.Text.Trim();
        draft.CopyActionFrom(Form.Read());
        FillBox.Visibility = KeyFace.FillsItself(draft) ? Visibility.Collapsed : Visibility.Visible;
        Preview.Background = KeyFace.ParseBrush(draft.Color);
        Preview.Content = KeyFace.Build(draft);
    }

    void Section_Changed(object sender, SelectionChangedEventArgs e)
    {
        var style = Sections.SelectedItem as string == StyleTab;
        ActionSection.Visibility = Sections.SelectedItem as string == ActionTab ? Visibility.Visible : Visibility.Collapsed;
        foreach (var extra in Extras) extra.Section.Visibility = Sections.SelectedItem as string == extra.Tab ? Visibility.Visible : Visibility.Collapsed;
        StyleSection.Visibility = style ? Visibility.Visible : Visibility.Collapsed;
        if (style && Fonts.SelectedItem != null) Dispatcher.BeginInvoke(() => Fonts.ScrollIntoView(Fonts.SelectedItem), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    void Font_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!ready || Fonts.SelectedItem is not string font) return;
        draft.FontName = font == BaseFont ? "" : font;
        Refresh();
    }

    void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!ready) return;
        draft.FontSize = SizeSlider.Value;
        SizeText.Text = draft.FontSize.ToString("0");
        Refresh();
    }

    void Label_Changed(object sender, TextChangedEventArgs e) => Refresh();

    void SetIcon(string glyph, string image)
    {
        (draft.Icon, draft.Image) = (glyph, image);
        Refresh();
    }

    void Icon_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ready && Icons.SelectedItem is IconChoice choice) SetIcon(choice.Glyph, choice.Image);
    }

    void AutoIcon_Click(object sender, RoutedEventArgs e)
    {
        Icons.SelectedItem = null;
        SetIcon("", "");
    }

    void Fill_Click(object sender, RoutedEventArgs e)
    {
        draft.ImageFill = FillBox.IsChecked == true;
        Refresh();
    }

    void UseImage(string name)
    {
        SetIcon("", name);
        LoadIcons();
    }

    void Create_Click(object sender, RoutedEventArgs e)
    {
        var creator = new IconWindow { Owner = this, Topmost = Topmost };
        if (creator.ShowDialog() != true) return;
        draft.ImageFill = false;
        FillBox.IsChecked = false;
        UseImage(creator.Result);
    }

    // ---- Bibliothèque d'icônes ----

    static readonly string[] ImageTypes = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico" };

    void AddIcons_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Ajouter des icônes", Multiselect = true, Filter = "Images|" + string.Join(";", ImageTypes.Select(t => "*" + t)) };
        if (dialog.ShowDialog(this) == true) AddIcons(dialog.FileNames);
    }

    void Icons_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy & e.AllowedEffects : DragDropEffects.None;
        e.Handled = true;
    }

    void Icons_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files) AddIcons(files);
    }

    /// <summary>Copie des images dans la bibliothèque ; une image seule est posée tout de suite sur le bouton.</summary>
    void AddIcons(string[] files)
    {
        var added = new List<string>();
        try
        {
            foreach (var file in files)
                if (ImageTypes.Contains(Path.GetExtension(file).ToLowerInvariant()) && KeyFace.LoadImage(file) != null) added.Add(Store.ImportImage(file));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { LoadIcons(); Error.Text = "Image impossible à copier : " + ex.Message; return; }
        if (added.Count == 1) UseImage(added[0]);
        else LoadIcons();
        IconScroll.ScrollToTop();
        var refused = files.Length - added.Count;
        Error.Text = (added.Count > 1 ? $"{added.Count} icônes ajoutées : clique sur celle que tu veux. " : "")
            + (refused > 0 ? $"{refused} fichier(s) refusé(s) : il faut des images PNG, JPG, BMP, GIF ou ICO." : "");
    }

    static IconChoice? ChoiceAt(object source) => (ItemsControl.ContainerFromElement(null, (DependencyObject)source) as ListBoxItem)?.Content as IconChoice;

    // Le clic droit ne doit pas changer l'icône du bouton.
    void Icons_RightDown(object sender, System.Windows.Input.MouseButtonEventArgs e) => e.Handled = true;

    void Icons_RightUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (ChoiceAt(e.OriginalSource) is not { Image: not "" } choice) return;
        var item = new MenuItem { Header = "Retirer de la bibliothèque" };
        item.Click += (_, _) => RemoveIcon(choice.Image);
        new ContextMenu { PlacementTarget = Icons, Items = { item }, IsOpen = true };
    }

    void RemoveIcon(string image)
    {
        if (draft.Image == image || config.Profiles.SelectMany(p => p.AllButtons()).Any(b => b.Image == image))
        {
            Error.Text = "Cette icône est utilisée par un bouton : change d'abord l'icône de ce bouton.";
            return;
        }
        if (MessageBox.Show(this, "Retirer cette icône de la bibliothèque ? Ton fichier d'origine n'est pas touché.", "RV Deck",
            MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        try { File.Delete(Store.ImagePath(image)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error.Text = "Suppression impossible : " + ex.Message; return; }
        LoadIcons();
    }

    // ---- Fermeture ----

    static string Text(List<DeckAction> steps) => System.Text.Json.JsonSerializer.Serialize(steps, Store.Json);

    /// <summary>Annuler, Échap ou la croix ne font pas perdre des étapes sans prévenir.</summary>
    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || DialogResult == true) return;
        var steps = ReadSteps();
        if (steps.Count == 0 || Text(steps) == savedSteps) return;
        var answer = MessageBox.Show(this, $"Enregistrer ce scénario ({steps.Count} étape{(steps.Count > 1 ? "s" : "")}) avant de fermer ?", "RV Deck",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.No) return;
        e.Cancel = true;
        if (answer == MessageBoxResult.Yes) Dispatcher.BeginInvoke(() => Save_Click(this, new RoutedEventArgs()));
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        Refresh();
        if (Form.Problem() is { } problem) { Sections.SelectedIndex = 0; Error.Text = problem; return; }
        if (Extras.FirstOrDefault(x => x.Problem != null) is { } wrong) { Sections.SelectedItem = wrong.Tab; Error.Text = wrong.Problem; return; }
        draft.Steps = Form.ReadSteps();
        // Un plugin Elgato affiche lui-même son titre sur la touche.
        if (isNew && draft.Label == "" && draft.Action != ActionKind.Elgato) draft.Label = Catalog.ShortName(draft, config);
        (draft.Double, draft.Triple) = (twice.Read(draft.Label), thrice.Read(draft.Label));
        DialogResult = true;
    }
}
