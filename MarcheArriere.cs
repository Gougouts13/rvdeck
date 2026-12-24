using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace RVDeck;

/// Marche arrière / rétablir sur la liste des étapes d'un scénario.
public sealed class MarcheArriere
{
    

    private readonly IList steps;
    private readonly ListBox list;
    private readonly StackPanel panel;
    private readonly Stack<object[]> back = new(), forward = new();
    private readonly Button undo = new() { Content = "Marche arrière", Margin = new Thickness(0, 0, 8, 0), ToolTip = "Annule ton dernier changement sur les étapes (Ctrl + Z)" };
    private readonly Button redo = new() { Content = "Rétablir", ToolTip = "Refait ce que tu viens d'annuler (Ctrl + Y)" };
    private object[] current = Array.Empty<object>();
    private bool ready, applying;

    public static void Attach(UserControl form, IList steps, ListBox list, StackPanel panel) => _ = new MarcheArriere(form, steps, list, panel);

    private MarcheArriere(UserControl form, IList steps, ListBox list, StackPanel panel)
    {
        this.steps = steps; this.list = list; this.panel = panel;
        foreach (var b in new[] { undo, redo })
        {
            if (Application.Current?.TryFindResource("Flat") is Style s) b.Style = s;
            ToolTipService.SetShowOnDisabled(b, true);
        }
        undo.Click += (_, _) => Go(back, forward);
        redo.Click += (_, _) => Go(forward, back);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        row.Children.Add(undo); row.Children.Add(redo);
        // juste au-dessus de la liste
        int at = 0;
        for (DependencyObject? d = list; d != null; d = LogicalTreeHelper.GetParent(d))
            if (d is UIElement u && panel.Children.Contains(u)) { at = panel.Children.IndexOf(u); break; }
        panel.Children.Insert(at, row);
        Show();
        ((INotifyCollectionChanged)steps).CollectionChanged += (_, _) => Changed();
        form.Loaded += (_, _) =>
        {
            if (ready) return;
            ready = true;               // les étapes déjà enregistrées sont le point de départ
            current = steps.Cast<object>().ToArray();
            if (Window.GetWindow(form) is { } w) w.PreviewKeyDown += Keys;
        };
    }

    private void Changed()
    {
        if (!ready || applying) return;
        back.Push(current);
        forward.Clear();
        current = steps.Cast<object>().ToArray();
        Show();
    }

    private void Go(Stack<object[]> from, Stack<object[]> to)
    {
        if (from.Count == 0) return;
        var target = from.Pop();
        to.Push(current);
        int diff = 0;
        while (diff < target.Length && diff < current.Length && ReferenceEquals(target[diff], current[diff])) diff++;
        applying = true;
        try { steps.Clear(); foreach (var s in target) steps.Add(s); }
        finally { applying = false; }
        current = target;
        list.SelectedIndex = Math.Min(diff, target.Length - 1);
        Show();
    }

    private void Show()
    {
        undo.IsEnabled = back.Count > 0; redo.IsEnabled = forward.Count > 0;
        undo.Opacity = undo.IsEnabled ? 1 : 0.4; redo.Opacity = redo.IsEnabled ? 1 : 0.4;
    }

    private void Keys(object sender, KeyEventArgs e)
    {
        if (!panel.IsVisible || Keyboard.Modifiers != ModifierKeys.Control || Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Z) { Go(back, forward); e.Handled = true; }
        else if (e.Key == Key.Y) { Go(forward, back); e.Handled = true; }
    }

    // ---- Fenêtre principale : étape ajoutée en glissant une action sur un bouton ----

    private sealed record Ajout(IList Boutons, int Index, object Avant, object Apres);
    private static readonly Stack<Ajout> ajouts = new();
    private static Action? commit;
    private static Action<string>? notify;
    private static TextBlock? status;
    private static string offered = "";

    public static void AttachMain(Window _, TextBlock statusText, Action commitAction, Action<string> notifyAction)
    {
        commit = commitAction; notify = notifyAction; status = statusText;
        statusText.MouseLeftButtonUp += (_, _) => { if (offered != "" && statusText.Text == offered) UndoAdd(); };
    }

    internal static void Save() => commit?.Invoke();
    internal static void Say(string message) => notify?.Invoke(message);

    /// Remplace « Buttons[index] = bouton » quand une étape est ajoutée à la suite.
    public static void SetChained(IList buttons, int index, object button)
    {
        ajouts.Push(new Ajout(buttons, index, buttons[index]!, button));
        buttons[index] = button;
        status?.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            offered = status!.Text + " Clique ici pour annuler.";
            status.Text = offered; status.ToolTip = offered;
        });
    }

    private static bool UndoAdd()
    {
        while (ajouts.Count > 0)
        {
            var a = ajouts.Pop();
            // le bouton a été modifié, déplacé ou supprimé depuis : ne pas écraser ce travail
            if (a.Index >= a.Boutons.Count || !ReferenceEquals(a.Boutons[a.Index], a.Apres)) continue;
            a.Boutons[a.Index] = a.Avant;
            commit?.Invoke();
            notify?.Invoke("Dernière étape ajoutée annulée.");
            return true;
        }
        return false;
    }
}
