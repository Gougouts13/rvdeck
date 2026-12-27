using System.Runtime.InteropServices;
using System.Text;

namespace RVDeck;

/// <summary>Agrandit la fenêtre qu'une action vient d'ouvrir, même si le programme tournait déjà.</summary>
public static class PleinEcran
{
    [DllImport("user32.dll")] static extern bool ShowWindowAsync(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr window, StringBuilder text, int max);

    // Fenêtres déjà attribuées à une action : un scénario peut en ouvrir plusieurs à la suite.
    static readonly HashSet<IntPtr> taken = new();

    static string TitleOf(IntPtr window)
    {
        var text = new StringBuilder(512);
        GetWindowText(window, text, text.Capacity);
        return text.ToString();
    }

    /// <summary>À appeler juste avant d'ouvrir ; la fenêtre est ensuite attendue sans bloquer la suite.</summary>
    public static Action Prepare(bool site)
    {
        var before = Native.TopWindows().ToHashSet();
        taken.IntersectWith(before);
        var front = Native.ForegroundApp();
        var title = TitleOf(front);
        return async () =>
        {
            for (var waited = 0; waited < 10000; waited += 150)
            {
                await Task.Delay(150);
                var target = Native.TopWindows().FirstOrDefault(w => !before.Contains(w) && !taken.Contains(w) && Native.CanMaximize(w));
                // Programme déjà ouvert : sa fenêtre revient devant ou, pour un site, reçoit un nouvel onglet.
                if (target == IntPtr.Zero && waited < 3000)
                {
                    var now = Native.ForegroundApp();
                    if (now != IntPtr.Zero && before.Contains(now) && Native.CanMaximize(now)
                        && (now != front || (site && Native.IsBrowser(now) && TitleOf(now) != title))) target = now;
                }
                if (target == IntPtr.Zero) continue;
                if (!before.Contains(target)) taken.Add(target);
                if (!IsZoomed(target)) ShowWindowAsync(target, 3);
                return;
            }
        };
    }
}
