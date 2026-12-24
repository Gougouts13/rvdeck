using System.Security.Cryptography;
using System.Text;
using System.Windows;

namespace RVDeck;

public partial class App : Application
{
    Mutex? single;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Une seule fenêtre par dossier de réglages, pour que deux copies ne s'écrasent pas.
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Store.DataDir.ToLowerInvariant())))[..16];
        single = new Mutex(true, "RVDeck." + id, out var first);
        if (!first && e.Args.Contains(Updater.RestartArg))
        {
            // Après une mise à jour, l'ancienne version finit de se fermer.
            try { first = single.WaitOne(TimeSpan.FromSeconds(20)); }
            catch (AbandonedMutexException) { first = true; }
        }
        if (!first)
        {
            MessageBox.Show("RV Deck est déjà ouvert.", "RV Deck", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }
        Updater.CleanUp();
        MainWindow = new MainWindow();
        MainWindow.Show();
    }
}
