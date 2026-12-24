using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RVDeck;

/// <summary>Mises à jour : cherche la dernière version publiée sur GitHub, la télécharge, remplace le programme et redémarre.</summary>
public static class Updater
{
    /// <summary>Donné à la nouvelle version, qui attend alors la fermeture de l'ancienne.</summary>
    public const string RestartArg = "--maj";

    record Release(Version Version, string Url, long Size, string Digest);

    static readonly HttpClient Http = CreateClient();
    static bool busy;

    static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("RVDeck-Updater");
        return client;
    }

    static string ReleaseUrl => Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "UpdateUrl").Value!;
    static Version Current => Version.Parse(AboutWindow.Version);
    static string ExePath => Environment.ProcessPath!;

    /// <summary>Supprime le programme remplacé par la dernière mise à jour.</summary>
    public static void CleanUp() => Task.Run(async () =>
    {
        for (int i = 0; i < 10 && File.Exists(ExePath + ".old"); i++)
        {
            try { File.Delete(ExePath + ".old"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(1000); }
        }
    });

    static async Task<Release?> LatestAsync()
    {
        using var json = JsonDocument.Parse(await Http.GetStringAsync(ReleaseUrl));
        if (!Version.TryParse(json.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v'), out var version)) return null;
        foreach (var asset in json.RootElement.GetProperty("assets").EnumerateArray())
            if (asset.GetProperty("name").GetString()!.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return new(version, asset.GetProperty("browser_download_url").GetString()!, asset.GetProperty("size").GetInt64(),
                    asset.TryGetProperty("digest", out var digest) ? digest.GetString() ?? "" : "");
        return null;
    }

    /// <summary>Vérifie une fois par jour, sans rien dire s'il n'y a rien de nouveau.</summary>
    public static async Task AutoCheckAsync(Window owner, DeckConfig config)
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (config.LastUpdateCheck == today) return;
        if (await CheckAsync(owner, false)) config.LastUpdateCheck = today;
    }

    /// <summary>Renvoie vrai si GitHub a répondu.</summary>
    public static async Task<bool> CheckAsync(Window owner, bool manual)
    {
        if (busy) return false;
        busy = true;
        try
        {
            Release? release;
            try { release = await LatestAsync(); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                if (manual) Show(owner, "Impossible de vérifier les mises à jour :\n" + e.Message, MessageBoxImage.Warning);
                return false;
            }
            if (release == null || release.Version <= Current)
            {
                if (manual) Show(owner, $"RV Deck est à jour (version {Current}).", MessageBoxImage.Information);
                return true;
            }
            if (MessageBox.Show(owner, $"Une nouvelle version de RV Deck est disponible : {release.Version} (tu as la {Current}).\n\n" +
                "L'installer maintenant ? RV Deck va redémarrer. Tes boutons et réglages sont gardés.",
                "Mise à jour", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes) await InstallAsync(owner, release);
            return true;
        }
        finally { busy = false; }
    }

    static void Show(Window owner, string text, MessageBoxImage icon) => MessageBox.Show(owner, text, "Mise à jour", MessageBoxButton.OK, icon);

    static async Task InstallAsync(Window owner, Release release)
    {
        var bar = new ProgressBar { Height = 12, Width = 320, Margin = new Thickness(0, 12, 0, 0) };
        var progress = new Window
        {
            Title = "Mise à jour", Owner = owner, Topmost = owner.Topmost, SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.CenterOwner, FontFamily = new FontFamily("Segoe UI"),
            Background = (Brush)owner.FindResource("Panel"), Foreground = (Brush)owner.FindResource("Ink"),
            Content = new StackPanel { Margin = new Thickness(24), Children = { new TextBlock { Text = $"Téléchargement de RV Deck {release.Version}…", FontSize = 14 }, bar } }
        };
        Native.DarkTitle(progress);
        progress.Show();

        var (exe, fresh, old) = (ExePath, ExePath + ".new", ExePath + ".old");
        try
        {
            using (var response = await Http.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead))
            {
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync();
                await using var target = File.Create(fresh);
                var buffer = new byte[81920];
                long done = 0;
                for (int read; (read = await source.ReadAsync(buffer)) > 0;)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read));
                    done += read;
                    bar.Value = 100.0 * done / Math.Max(1, release.Size);
                }
            }
            Verify(fresh, release);

            // Un programme en cours peut être renommé, pas écrasé.
            File.Move(exe, old, true);
            File.Move(fresh, exe);
            Process.Start(new ProcessStartInfo(exe, RestartArg) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            Application.Current.MainWindow.Close(); // enregistre les réglages et arrête les plugins
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException or Win32Exception)
        {
            progress.Close();
            try
            {
                File.Delete(fresh);
                if (File.Exists(old)) File.Move(old, exe, true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Show(owner, "La mise à jour a échoué, RV Deck n'a pas changé :\n" + e.Message, MessageBoxImage.Warning);
        }
    }

    /// <summary>Le fichier reçu doit être complet et identique à celui publié.</summary>
    static void Verify(string file, Release release)
    {
        var bytes = File.ReadAllBytes(file);
        if (bytes.Length != release.Size || bytes.Length < 2 || bytes[0] != 'M' || bytes[1] != 'Z') throw new IOException("fichier reçu incomplet.");
        if (release.Digest != "" && !release.Digest.Equals("sha256:" + Convert.ToHexString(SHA256.HashData(bytes)), StringComparison.OrdinalIgnoreCase))
            throw new IOException("fichier reçu différent de celui publié.");
    }
}
