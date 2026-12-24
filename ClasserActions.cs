using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace RVDeck;

/// Classement de la liste d'actions : glisser, A à Z, catégories. Gardé dans data\ordre-actions.json.
public sealed class ClasserActions
{
    public sealed class Place { public string Action { get; set; } = ""; public string Categorie { get; set; } = ""; }

    private static ClasserActions? instance;
    private readonly StackPanel panel;
    private readonly string file;
    private readonly Dictionary<string, Button> buttons = new();
    private List<Place> origin = new(), order = new();
    private List<Place>? before;      // pour annuler le dernier classement
    private bool custom;
    private Button? dragged;
    private Ligne? line;

    /// Appelé à la fin de RenderLibrary, quand la liste vient d'être reconstruite.
    public static void Apply(StackPanel library, string dataDir)
    {
        if (instance?.panel != library) instance = new ClasserActions(library, dataDir);
        instance.Read();
        instance.Show();
    }

    private ClasserActions(StackPanel library, string dataDir)
    {
        panel = library; file = Path.Combine(dataDir, "ordre-actions.json");
        try
        {
            if (File.Exists(file) && JsonSerializer.Deserialize<List<Place>>(File.ReadAllText(file)) is { Count: > 0 } saved)
            { order = saved.Where(p => p?.Action is not null && p.Categorie is not null).ToList(); custom = order.Count > 0; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        panel.Background ??= Brushes.Transparent;
        panel.AllowDrop = true;
        panel.PreviewDragOver += Over;
        panel.PreviewDrop += Drop;
        panel.DragLeave += (_, _) => HideLine();
    }

    private static List<Place> Copy(IEnumerable<Place> l) => l.Select(p => new Place { Action = p.Action, Categorie = p.Categorie }).ToList();
    private static string NameOf(Button b) { var n = AutomationProperties.GetName(b); return n.StartsWith("Action : ") ? n[9..] : n; }

    private void Read()
    {
        buttons.Clear(); origin = new();
        string group = "";
        foreach (var child in panel.Children.Cast<UIElement>())
        {
            if (child is TextBlock t) group = t.Text;
            else if (child is Button b)
            {
                string key = NameOf(b) + "|" + b.ToolTip, k = key;
                for (int i = 2; buttons.ContainsKey(k); i++) k = key + "|" + i;
                buttons[k] = b;
                origin.Add(new Place { Action = k, Categorie = group });
                b.PreviewMouseLeftButtonDown += (_, _) => dragged = b;
                b.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; ActionMenu(b, k); };
            }
        }
        if (!custom) { order = Copy(origin); return; }
        foreach (var p in origin.Where(p => order.All(o => o.Action != p.Action)))   // nouvelle action (plugin ajouté)
        {
            int at = order.FindLastIndex(o => o.Categorie == p.Categorie);
            order.Insert(at < 0 ? order.Count : at + 1, new Place { Action = p.Action, Categorie = p.Categorie });
        }
    }

    private List<string> Groups() => order.Where(p => buttons.ContainsKey(p.Action)).Select(p => p.Categorie).Distinct().OrderBy(g => g == "" ? 0 : 1).ToList();
    private List<Place> Shown(string group) => order.Where(p => p.Categorie == group && buttons.ContainsKey(p.Action)).ToList();

    private void Show()
    {
        panel.Children.Clear();
        var tool = new Button { Content = "Classer les actions…", Focusable = false, Margin = new Thickness(0, 0, 4, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
        if (Application.Current?.TryFindResource("Flat") is Style flat) tool.Style = flat;
        tool.Click += (_, _) => Menu(tool, General());
        panel.Children.Add(tool);
        foreach (var g in Groups())
        {
            if (g != "")
            {
                var head = new TextBlock { Text = g, Margin = new Thickness(4, 12, 0, 6), Tag = g, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = "Clic droit pour renommer ou déplacer cette catégorie" };
                if (Application.Current?.TryFindResource("Caption") is Style c) head.Style = c;
                head.PreviewMouseRightButtonUp += (_, e) => { e.Handled = true; GroupMenu(head, g); };
                panel.Children.Add(head);
            }
            foreach (var p in Shown(g)) panel.Children.Add(buttons[p.Action]);
        }
    }

    private void Change(Action edit)
    {
        var old = Copy(order);
        edit();
        order = order.GroupBy(p => p.Categorie).OrderBy(g => g.Key == "" ? 0 : 1).SelectMany(g => g).ToList();
        before = old; Store(true);
    }

    private void Store(bool isCustom)
    {
        custom = isCustom;
        Show();
        try
        {
            if (!custom) { File.Delete(file); return; }
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(order, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            File.Move(file + ".tmp", file, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { MessageBox.Show(Window.GetWindow(panel)!, "Le classement n'a pas pu être enregistré : " + ex.Message, "RV Deck"); }
    }

    // ---- Menus ----

    private void Menu(UIElement target, IEnumerable<(string, bool, Action)> entries)
    {
        Window.GetWindow(panel)?.Activate();
        var menu = new ContextMenu { PlacementTarget = target };
        foreach (var (text, enabled, run) in entries)
        {
            var item = new MenuItem { Header = text.Replace("_", "__"), IsEnabled = enabled };
            item.Click += (_, _) => run();
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private List<(string, bool, Action)> General() => new()
    {
        ("Classer de A à Z", true, () => Change(Sort)),
        ("Remettre l'ordre d'origine", custom, () => { before = Copy(order); order = Copy(origin); Store(false); }),
        ("Annuler le dernier classement", before != null, () => { var b = before!; before = Copy(order); order = b; Store(true); }),
    };

    /// A à Z dans chaque catégorie ; l'ordre des catégories ne bouge pas.
    private void Sort()
    {
        var groups = order.Select(p => p.Categorie).Distinct().ToList();
        order = order.OrderBy(p => groups.IndexOf(p.Categorie)).ThenBy(p => p.Action, StringComparer.Create(new CultureInfo("fr-FR"), true)).ToList();
    }

    private void ActionMenu(Button b, string key)
    {
        var me = order.First(p => p.Action == key);
        var mine = Shown(me.Categorie);
        int i = mine.IndexOf(me);
        Menu(b, new List<(string, bool, Action)>
        {
            ("Monter", i > 0, () => Move(me, me.Categorie, mine[i - 1])),
            ("Descendre", i < mine.Count - 1, () => Move(me, me.Categorie, i + 2 < mine.Count ? mine[i + 2] : null)),
            ("Mettre en premier", i > 0, () => Move(me, me.Categorie, mine[0])),
            ("Ranger dans une catégorie…", true, () => CategoryMenu(b, me)),
        }.Concat(General()));
    }

    private void CategoryMenu(Button b, Place me)
    {
        var list = Groups().Where(g => g != "").Select(g => (g, g != me.Categorie, (Action)(() => Move(me, g, null)))).ToList();
        list.Add(("Nouvelle catégorie…", true, () => { if (Ask("Nouvelle catégorie", "") is { } n) Move(me, n, null); }));
        if (me.Categorie != "") list.Add(("Sans catégorie", true, () => Move(me, "", null)));
        Menu(b, list);
    }

    private void GroupMenu(UIElement head, string g)
    {
        var all = Groups().Where(x => x != "").ToList();
        int i = all.IndexOf(g);
        void Swap(int with) => Change(() =>
        {
            (all[i], all[with]) = (all[with], all[i]);
            order = order.OrderBy(p => all.IndexOf(p.Categorie) is var n && n < 0 ? int.MaxValue : n).ToList();
        });
        Menu(head, new List<(string, bool, Action)>
        {
            ("Renommer…", true, () => { if (Ask("Renommer la catégorie", g) is { } n && n != g) Change(() => { foreach (var p in order.Where(p => p.Categorie == g)) p.Categorie = n; }); }),
            ("Monter la catégorie", i > 0, () => Swap(i - 1)),
            ("Descendre la catégorie", i < all.Count - 1, () => Swap(i + 1)),
        });
    }

    /// Place une action dans une catégorie, avant une autre (ou à la fin).
    private void Move(Place me, string group, Place? next)
    {
        if (next == me) return;
        Change(() =>
        {
            order.Remove(me);
            me.Categorie = group;
            int at = next != null ? order.IndexOf(next) : order.FindLastIndex(p => p.Categorie == group) + 1;
            order.Insert(next == null && at == 0 ? order.Count : at, me);
        });
    }

    private string? Ask(string title, string value)
    {
        var owner = Window.GetWindow(panel)!;
        var box = new TextBox { Text = value, MaxLength = 40, Margin = new Thickness(0, 8, 0, 14) };
        var ok = new Button { Content = "Valider", IsDefault = true };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Margin = new Thickness(0, 0, 8, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } };
        var body = new StackPanel { Margin = new Thickness(20), Children = { new TextBlock { Text = "Nom de la catégorie" }, box, row } };
        var w = new Window { Title = title, Owner = owner, Topmost = owner.Topmost, Width = 340, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = new FontFamily("Segoe UI"), Content = body };
        if (w.TryFindResource("Panel") is Brush bg) w.Background = bg;
        if (w.TryFindResource("Ink") is Brush ink) w.Foreground = ink;
        if (w.TryFindResource("Primary") is Style ps) ok.Style = ps;
        if (w.TryFindResource("Flat") is Style fs) cancel.Style = fs;
        ok.Click += (_, _) => { if (box.Text.Trim() != "") w.DialogResult = true; else box.Focus(); };
        w.Loaded += (_, _) => { w.Activate(); box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }

    // ---- Glisser dans la liste ----

    private bool Mine(DragEventArgs e) => dragged != null && e.Data.GetDataPresent("RVDeckAction") && buttons.ContainsValue(dragged);

    private (string Group, Place? Next, double Y)? Target(DragEventArgs e)
    {
        double y = e.GetPosition(panel).Y, last = 0;
        string group = Groups().FirstOrDefault() ?? "";
        foreach (var c in panel.Children.Cast<FrameworkElement>())
        {
            double top = c.TranslatePoint(new Point(), panel).Y;
            if (c is TextBlock { Tag: string g })
            {
                if (y < top) return (group, null, last);
                group = g;
            }
            else if (c is Button b && buttons.FirstOrDefault(x => x.Value == b).Key is { } key && y < top + c.ActualHeight / 2)
                return (group, order.First(p => p.Action == key), top - 3);
            last = top + c.ActualHeight + 2;
        }
        return (group, null, last);
    }

    private void Over(object sender, DragEventArgs e)
    {
        if (!Mine(e)) return;
        e.Effects = DragDropEffects.Move; e.Handled = true;
        for (DependencyObject? d = panel; d != null; d = VisualTreeHelper.GetParent(d))
            if (d is ScrollViewer s)
            {
                double y = e.GetPosition(s).Y;
                if (y < 28) s.ScrollToVerticalOffset(s.VerticalOffset - 8); else if (y > s.ActualHeight - 28) s.ScrollToVerticalOffset(s.VerticalOffset + 8);
                break;
            }
        if (Target(e) is not { } t || AdornerLayer.GetAdornerLayer(panel) is not { } layer) return;
        if (line == null) layer.Add(line = new Ligne(panel));
        line.Y = t.Y; line.InvalidateVisual();
    }

    private void Drop(object sender, DragEventArgs e)
    {
        HideLine();
        if (!Mine(e)) return;
        e.Handled = true; e.Effects = DragDropEffects.Move;
        var key = buttons.First(x => x.Value == dragged).Key;
        var t = Target(e)!.Value; dragged = null;
        var me = order.First(p => p.Action == key);
        var mine = Shown(me.Categorie);
        int i = mine.IndexOf(me);
        if (t.Group == me.Categorie && (t.Next == me || t.Next == (i + 1 < mine.Count ? mine[i + 1] : null))) return;   // même place
        panel.Dispatcher.BeginInvoke(() => Move(me, t.Group, t.Next));
    }

    private void HideLine() { if (line != null) { AdornerLayer.GetAdornerLayer(panel)?.Remove(line); line = null; } }

    private sealed class Ligne : Adorner
    {
        public double Y;
        public Ligne(UIElement e) : base(e) { IsHitTestVisible = false; }
        protected override void OnRender(DrawingContext d) =>
            d.DrawRectangle(Application.Current?.TryFindResource("Accent") as Brush ?? Brushes.Orange, null, new Rect(0, Y - 1.5, Math.Max(0, AdornedElement.RenderSize.Width - 4), 3));
    }
}
