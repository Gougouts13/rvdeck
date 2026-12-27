using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace RVDeck;

/// <summary>Exécute une action. Les changements de page et de profil sont gérés par la fenêtre.</summary>
public static class ActionRunner
{
    /// <returns>Message à afficher, ou une chaîne vide.</returns>
    public static async Task<string> RunAsync(DeckAction a, CancellationToken token)
    {
        switch (a.Action)
        {
            case ActionKind.Launch:
                var enlarge = a.Windowed ? null : PleinEcran.Prepare(false);
                if (a.OpenWith == "") Open(a.Target, a.Args);
                else Open(a.OpenWith, $"{a.Args} \"{a.Target}\"".Trim());
                enlarge?.Invoke();
                break;
            case ActionKind.Web:
                var url = a.Target.Contains("://") || a.Target.StartsWith("mailto:") ? a.Target : "https://" + a.Target;
                // Un guillemet dans l'adresse ne doit pas ajouter de paramètres au programme choisi.
                var enlargeSite = a.Windowed ? null : PleinEcran.Prepare(true);
                if (a.OpenWith == "") Open(url, "");
                else Open(a.OpenWith, $"\"{url.Replace("\"", "%22")}\"");
                enlargeSite?.Invoke();
                break;
            case ActionKind.Elgato: await Elgato.PressAsync(a, token); break;
            case ActionKind.Close: return CloseApp(a.Target, a.Force);
            case ActionKind.Hotkey: await Native.SendHotkeyAsync(a); break;
            case ActionKind.Mouse: await Native.MouseAsync(a); break;
            case ActionKind.Text: await Native.TypeTextAsync(a.Target); break;
            case ActionKind.Media: if (Catalog.FindMedia(a.Target) is { } media) Native.TapKey(media.Vk); break;
            case ActionKind.Volume: return Audio.Apply(a.Target, a.Amount);
            case ActionKind.Brightness: return await ScreenLight.ApplyAsync(a.Target, a.Amount);
            case ActionKind.Delay: await Task.Delay(Math.Max(0, a.Amount), token); break;
            case ActionKind.Plugin: return await Plugins.RunAsync(a, token);
        }
        return "";
    }

    public static void Open(string target, string args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target, args)
            {
                UseShellExecute = true,
                WorkingDirectory = File.Exists(target) ? Path.GetDirectoryName(target) : ""
            })?.Dispose();
        }
        catch (Win32Exception e) when (e.NativeErrorCode is 2 or 3) { throw new FileNotFoundException($"« {target} » est introuvable."); }
    }

    static string CloseApp(string name, bool force)
    {
        if (name == "")
        {
            Native.CloseActiveWindow();
            return "";
        }
        var windows = Native.AppWindows().Where(w => w.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (force)
        {
            var processes = Process.GetProcessesByName(name);
            if (processes.Length == 0) return $"{name} n'est pas ouvert.";
            foreach (var process in processes)
                using (process) process.Kill();
            return $"{name} fermé.";
        }
        if (windows.Count == 0) return $"{name} n'est pas ouvert.";
        foreach (var window in windows) Native.CloseWindow(window.Window);
        return $"Fermeture de {name}.";
    }
}
