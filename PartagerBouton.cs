using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace RVDeck;

/// Exporter / importer un seul bouton (.rvbouton). Même format qu'un profil RV Deck, avec un seul bouton dedans.
public static class PartagerBouton
{
    private const string Filter = "Bouton RV Deck|*.rvbouton";
    private const string Marque = "Bouton RV Deck";

    /// Ajoute les deux entrées au menu du clic droit sur un bouton.
    public static ValueTuple<string, bool, Action>[] Menu(ValueTuple<string, bool, Action>[] entries, Window main, DeckPage page, int index) =>
        entries.Append(("Exporter ce bouton…", !page.Buttons[index].IsEmpty, () => Export(main, page.Buttons[index])))
               .Append(("Importer un bouton ici…", true, () => Import(main, page, index))).ToArray();

    private static void Export(Window main, DeckButton button)
    {
        string name = string.Concat((button.Label.Trim() is { Length: > 0 } l ? l : "Bouton").Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var dialog = new SaveFileDialog { Title = "Exporter le bouton", FileName = name + ".rvbouton", DefaultExt = ".rvbouton", Filter = Filter };
        if (dialog.ShowDialog(main) != true) return;
        try
        {
            var page = new DeckPage { Name = Marque, Buttons = new List<DeckButton> { button } };
            ProfileFile.Export(new DeckProfile { Name = Marque, Pages = new List<DeckPage> { page } }, dialog.FileName);
            MarcheArriere.Say($"Bouton « {name} » exporté.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MarcheArriere.Say("Export impossible : " + ex.Message); }
    }

    private static void Import(Window main, DeckPage page, int index)
    {
        var dialog = new OpenFileDialog { Title = "Importer un bouton", Filter = Filter };
        if (dialog.ShowDialog(main) != true) return;
        try
        {
            var profile = ProfileFile.Import(dialog.FileName);
            var button = profile.Name == Marque ? profile.Pages[0].Buttons.FirstOrDefault(b => !b.IsEmpty) : null;
            if (button == null) throw new InvalidDataException("ce fichier n'est pas un bouton RV Deck");
            var old = page.Buttons[index];
            if (!old.IsEmpty && MessageBox.Show(main, $"Remplacer « {(old.Label == "" ? "ce bouton" : old.Label)} » par le bouton importé ?" + (old.Folder != null ? "\nLe contenu du dossier sera supprimé." : ""),
                    "RV Deck", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            page.Buttons[index] = button;
            MarcheArriere.Save();
            int missing = ProfileFile.MissingPlugins(profile);
            MarcheArriere.Say($"Bouton « {(button.Label == "" ? "sans nom" : button.Label)} » importé." + (missing > 0 ? $" Plugins à installer pour {missing} action(s)." : ""));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        { MarcheArriere.Say("Import impossible : " + ex.Message); }
    }
}
