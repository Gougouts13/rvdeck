using System;
using System.Linq;
using System.Media;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RVDeck;

/// Enregistre la position de la souris : F8, Ctrl + Maj, ou bouton avec compte à rebours.
public sealed class CaptureSouris
{
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);

    private readonly TextBlock position;
    private readonly TextBox xBox, yBox;
    private readonly StackPanel panel;
    private readonly DispatcherTimer timer;
    private readonly Button button = new();
    private readonly TextBlock info = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private bool keyWasDown = true;
    private long lastTick, captureAt;

    public static void Attach(UserControl form, DispatcherTimer timer, StackPanel panel, TextBlock position, TextBox x, TextBox y)
        => _ = new CaptureSouris(form, timer, panel, position, x, y);

    private CaptureSouris(UserControl form, DispatcherTimer timer, StackPanel panel, TextBlock position, TextBox x, TextBox y)
    {
        this.timer = timer; this.panel = panel; this.position = position; xBox = x; yBox = y;
        var help = panel.Children.OfType<TextBlock>().FirstOrDefault(t => t.Text.Contains("F8"));
        if (help != null)
            help.Text = "Place la souris à l'endroit voulu, n'importe où sur l'écran, puis appuie sur F8 ou sur Ctrl + Maj. "
                      + "Ou clique sur le bouton : RV Deck se replie, tu places la souris, et il revient tout seul.";
        button.Content = Label;
        button.HorizontalAlignment = HorizontalAlignment.Left;
        button.Margin = new Thickness(0, 0, 0, 8);
        if (Application.Current?.TryFindResource("Flat") is Style style) button.Style = style;
        button.Click += (_, _) => { captureAt = Environment.TickCount64 + 4000; Fold(); };
        int at = help != null ? panel.Children.IndexOf(help) + 1 : panel.Children.Count;
        panel.Children.Insert(at, button);
        panel.Children.Insert(at + 1, info);
        timer.Tick += (_, _) => Tick();
        form.Loaded += (_, _) =>
        {
            inStep = Window.GetWindow(form)?.GetType().Name == "StepWindow";
            button.Content = Label;
            if (inStep && help != null)
                help.Text = "Choisis d'abord le clic voulu, plus bas. Clique ensuite sur le bouton : RV Deck se replie, tu places la souris, "
                          + "et l'étape est validée toute seule. F8 ou Ctrl + Maj enregistrent la position sans valider.";
        };
        form.Loaded += (_, _) => { if (panel.Visibility == Visibility.Visible) timer.Start(); };
        form.Unloaded += (_, _) => Cancel();
    }

    private string Label => inStep ? "Enregistrer dans 4 secondes et valider l'étape" : "Enregistrer dans 4 secondes";
    private bool inStep;   // fenêtre « Étape du scénario »

    /// Clique sur « Valider l'étape » à la place de l'utilisateur.
    private void ValidateStep()
    {
        static System.Collections.Generic.IEnumerable<Button> Buttons(DependencyObject o) =>
            LogicalTreeHelper.GetChildren(o).OfType<DependencyObject>().SelectMany(c => c is Button b ? new[] { b } : Buttons(c));
        if (Window.GetWindow(panel) is { } w && Buttons(w).FirstOrDefault(b => b.Content as string == "Valider l'étape") is { } ok)
            ok.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }

    private void Cancel() { captureAt = 0; button.Content = Label; Unfold(); }

    private Window? root, editor;
    private WindowState rootState;
    private readonly System.Collections.Generic.List<IntPtr> hidden = new();

    /// Réduit RV Deck pendant le compte à rebours. Les fenêtres d'édition sont cachées par Windows directement : Hide() de WPF les fermerait.
    private void Fold()
    {
        if (root != null || Window.GetWindow(panel) is not { } w) return;
        editor = w;
        for (; w.Owner != null; w = w.Owner)
        {
            var h = new System.Windows.Interop.WindowInteropHelper(w).Handle;
            hidden.Add(h); ShowWindow(h, 0);
        }
        root = w; rootState = w.WindowState;
        w.WindowState = WindowState.Minimized;
    }

    private void Unfold()
    {
        if (root is not { } w) return;
        root = null;
        if (w.WindowState == WindowState.Minimized) w.WindowState = rootState;
        for (int i = hidden.Count - 1; i >= 0; i--) ShowWindow(hidden[i], 8);   // de la plus basse à la plus haute
        hidden.Clear();
        if (editor is { IsLoaded: true } e) e.Activate();
        editor = null;
    }

    private void Tick()
    {
        long now = Environment.TickCount64;
        bool resumed = now - lastTick > 500;   // le panneau vient de s'ouvrir : ignorer les anciens appuis
        lastTick = now;
        bool ok = GetCursorPos(out var p);
        position.Text = $"X {p.X}   Y {p.Y}";

        short f8 = GetAsyncKeyState(0x77);
        bool f8Down = (f8 & 0x8000) != 0;
        bool ctrlShift = (GetAsyncKeyState(0x11) & 0x8000) != 0 && (GetAsyncKeyState(0x10) & 0x8000) != 0;
        bool down = f8Down || ctrlShift;
        bool tapped = !f8Down && (f8 & 1) != 0 && !keyWasDown;   // appui très bref entre deux lectures
        bool pressed = !resumed && ((down && !keyWasDown) || tapped);
        keyWasDown = down;

        if (panel.Visibility != Visibility.Visible) { Cancel(); return; }
        // l'autre onglet (action ou double-clic) a son propre panneau : seul celui qu'on voit enregistre
        if (captureAt == 0 && !panel.IsVisible) return;
        bool finished = false;
        if (captureAt != 0)
        {
            long left = captureAt - now;
            if (left <= 0) { finished = true; Cancel(); pressed = true; }
            else button.Content = $"Enregistrement dans {(left + 999) / 1000}…";
        }
        if (!pressed) return;
        bool fromButton = captureAt != 0 || finished;
        Cancel();
        if (!ok) { info.Text = "Windows n'a pas donné la position de la souris. Réessaie."; return; }
        xBox.Text = p.X.ToString();
        yBox.Text = p.Y.ToString();
        info.Text = $"Position enregistrée : X {p.X}, Y {p.Y}";
        SystemSounds.Asterisk.Play();
        if (fromButton && inStep) ValidateStep();
    }
}
