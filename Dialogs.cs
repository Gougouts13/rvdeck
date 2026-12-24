using System.Collections;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace RVDeck;

/// <summary>Réglage d'une étape de scénario.</summary>
public class StepWindow : Window
{
    readonly ActionForm form = new();

    StepWindow(Window owner, DeckAction step, DeckConfig config)
    {
        Native.DarkTitle(this);
        Owner = owner;
        Topmost = owner.Topmost;
        Title = "Étape du scénario";
        Width = 560;
        Height = 700;
        MaxHeight = SystemParameters.WorkArea.Height;
        Native.KeepOnScreen(this);
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = (Brush)FindResource("Panel");
        Foreground = (Brush)FindResource("Ink");

        var error = new TextBlock { Foreground = (Brush)FindResource("Accent"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var ok = new Button { Content = "Valider l'étape", Style = (Style)FindResource("Primary") };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Style = (Style)FindResource("Flat"), Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => { if (form.Problem() is { } problem) error.Text = problem; else DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Children = { cancel, ok } };
        DockPanel.SetDock(buttons, Dock.Right);
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0), Children = { buttons, error } };
        DockPanel.SetDock(footer, Dock.Bottom);
        Content = new DockPanel
        {
            Margin = new Thickness(20),
            Children = { footer, new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } }
        };
        form.Load(step, Array.Empty<DeckAction>(), config, true);
    }

    public static DeckAction? Ask(Window owner, DeckAction step, DeckConfig config)
    {
        var window = new StepWindow(owner, step, config);
        return window.ShowDialog() == true ? window.form.Read() : null;
    }
}

/// <summary>À propos : nom, version et auteur.</summary>
public class AboutWindow : Window
{
    public const string Author = "Herve.g";
    public static string Version => typeof(AboutWindow).Assembly.GetName().Version!.ToString(3);

    public AboutWindow(Window owner)
    {
        Native.DarkTitle(this);
        Native.KeepOnScreen(this);
        Owner = owner;
        Topmost = owner.Topmost;
        Title = "À propos de RV Deck";
        Width = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = (Brush)FindResource("Panel");
        Foreground = (Brush)FindResource("Ink");

        var close = new Button { Content = "Fermer", IsCancel = true, IsDefault = true, Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetName(close, "Fermer À propos");
        var update = new Button { Content = "Rechercher une mise à jour", Style = (Style)FindResource("Flat"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
        update.Click += async (_, _) =>
        {
            update.IsEnabled = false;
            await Updater.CheckAsync(this, true);
            update.IsEnabled = true;
        };
        TextBlock Line(string text, double size, string color, double below) => new()
        {
            Text = text, FontSize = size, Foreground = (Brush)FindResource(color), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, below)
        };
        var name = Line("RV Deck", 24, "Ink", 4);
        name.FontWeight = FontWeights.Bold;
        Content = new StackPanel
        {
            Margin = new Thickness(24),
            Children =
            {
                new Image { Source = owner.Icon, Width = 64, Height = 64, Margin = new Thickness(0, 0, 0, 12) },
                name, Line("Version " + Version, 14, "Muted", 12), Line("Créé par " + Author, 15, "Accent", 20), update, close
            }
        };
    }
}

public record AppEntry(string Name, string Target)
{
    ImageSource? icon;
    public ImageSource? Icon => icon ??= Native.FileIcon(Target);
}

/// <summary>Liste des applications installées (y compris celles du Microsoft Store).</summary>
public class AppPicker : Window
{
    public AppEntry? Result { get; private set; }

    /// <param name="programsOnly">Ne propose que les programmes dont le chemin .exe est connu.</param>
    public AppPicker(Window owner, bool programsOnly = false)
    {
        Native.DarkTitle(this);
        Owner = owner;
        Topmost = owner.Topmost;
        Title = "Mes applis";
        Width = 420;
        Height = 560;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = (Brush)FindResource("Panel");

        var search = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetName(search, "Rechercher une appli");
        DockPanel.SetDock(search, Dock.Top);

        var row = new FrameworkElementFactory(typeof(StackPanel));
        row.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(WidthProperty, 26.0);
        image.SetValue(HeightProperty, 26.0);
        image.SetBinding(Image.SourceProperty, new Binding("Icon"));
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(MarginProperty, new Thickness(12, 0, 0, 0));
        text.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        text.SetBinding(TextBlock.TextProperty, new Binding("Name"));
        row.AppendChild(image);
        row.AppendChild(text);
        var itemStyle = new Style(typeof(ListBoxItem), (Style)FindResource("RowItem"));
        itemStyle.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding("Name")));
        var list = new ListBox { Style = (Style)FindResource("Rows"), ItemContainerStyle = itemStyle, ItemTemplate = new DataTemplate { VisualTree = row } };
        AutomationProperties.SetName(list, "Applis installées");

        var choose = new Button { Content = "Choisir", IsDefault = true, Style = (Style)FindResource("Primary"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(choose, Dock.Bottom);
        void Accept() { if (list.SelectedItem is AppEntry entry) { Result = entry; DialogResult = true; } }
        choose.Click += (_, _) => Accept();
        list.MouseDoubleClick += (_, _) => Accept();

        var apps = Installed(programsOnly);
        list.ItemsSource = apps;
        search.TextChanged += (_, _) =>
        {
            list.ItemsSource = apps.Where(a => a.Name.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)).ToList();
            list.SelectedIndex = 0;
        };
        Content = new DockPanel { Margin = new Thickness(18), Children = { search, choose, list } };
        Loaded += (_, _) => search.Focus();
    }

    static List<AppEntry> Installed(bool programsOnly)
    {
        var apps = new List<AppEntry>();
        try
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!)!;
            foreach (dynamic item in (IEnumerable)shell.NameSpace("shell:AppsFolder").Items())
            {
                if (!programsOnly) { apps.Add(new AppEntry((string)item.Name, "shell:AppsFolder\\" + (string)item.Path)); continue; }
                if (item.ExtendedProperty("System.Link.TargetParsingPath") is string path
                    && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(path))
                    apps.Add(new AppEntry((string)item.Name, path));
            }
        }
        catch (COMException) { }
        return apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}
