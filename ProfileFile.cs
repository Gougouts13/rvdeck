using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RVDeck;

/// <summary>Un profil exporté : une archive avec profil.json et les images utilisées.</summary>
public static class ProfileFile
{
    public const string Extension = ".rvprofil";
    const string Entry = "profil.json";
    const long MaxSize = 20_000_000;

    public static void Export(DeckProfile profile, string path)
    {
        var temp = path + ".tmp";
        File.Delete(temp);
        using (var archive = ZipFile.Open(temp, ZipArchiveMode.Create))
        {
            using (var stream = archive.CreateEntry(Entry).Open()) JsonSerializer.Serialize(stream, profile, Store.Json);
            foreach (var image in Images(profile).Where(i => File.Exists(Store.ImagePath(i))))
                archive.CreateEntryFromFile(Store.ImagePath(image), "images/" + image);
        }
        File.Move(temp, path, true);
    }

    static IEnumerable<string> Images(DeckProfile profile) =>
        profile.AllButtons().Select(b => b.Image).Where(i => !string.IsNullOrEmpty(i)).Distinct();

    /// <summary>Lit un profil et lui donne de nouveaux identifiants, sans toucher aux profils existants.</summary>
    public static DeckProfile Import(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        var entry = archive.GetEntry(Entry) ?? throw new InvalidDataException("ce fichier n'est pas un profil RV Deck");
        if (entry.Length > MaxSize) throw new InvalidDataException("ce profil est trop gros");
        DeckProfile read;
        using (var stream = entry.Open())
            read = JsonSerializer.Deserialize<DeckProfile>(stream, Store.Json) ?? throw new InvalidDataException("ce profil est vide");
        Store.Normalize(read);
        if (read.Pages.Select(p => p.Id).Distinct().Count() != read.Pages.Count) throw new InvalidDataException("ce profil est abîmé");

        var names = new Dictionary<string, string>();
        foreach (var image in Images(read).ToList())
        {
            var source = archive.GetEntry("images/" + image);
            if (source == null || source.Length > MaxSize
                || !Regex.IsMatch(image, @"^[A-Za-z0-9_-]+\.(png|jpe?g|bmp|gif|ico)$", RegexOptions.IgnoreCase)) continue;
            var name = Store.NewImageName(Path.GetExtension(image));
            source.ExtractToFile(Store.ImagePath(name));
            names[image] = name;
        }
        foreach (var button in read.AllButtons()) button.Image = names.GetValueOrDefault(button.Image ?? "", "");
        return read.Duplicate(string.IsNullOrWhiteSpace(read.Name) ? "Profil importé" : read.Name);
    }

    /// <summary>Nombre d'actions dont le plugin n'est pas installé sur ce PC.</summary>
    public static int MissingPlugins(DeckProfile profile) => profile.AllButtons().SelectMany(b => b.Steps.Prepend(b))
        .Count(a => (a.Action == ActionKind.Plugin && Plugins.Find(a.Target) == null) || (a.Action == ActionKind.Elgato && Elgato.Find(a.Target) == null));
}
