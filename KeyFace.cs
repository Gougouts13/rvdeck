using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RVDeck;

/// <summary>Dessine le contenu d'une touche (utilisé par le deck et par l'aperçu de l'éditeur).</summary>
public static class KeyFace
{
    public static readonly FontFamily Glyphs = new("Segoe MDL2 Assets");

    public static readonly string[] Icons = (
        "E768 E769 E71A E892 E893 E995 E993 E74F E720 E8D6 E7F6 E714 E722 E8B2 E7F4 E7FC " +
        "E774 E71B E715 E8BD E716 E77B E787 E823 E80F E8B7 E8A5 E7C3 E8A7 E8EF E756 E943 " +
        "E765 E8D2 E70F E74E E8C8 E77F E8C6 E7A7 E7A6 E74D E749 E721 E896 E898 E753 E72C " +
        "E72B E72A E713 E72E E7E8 E734 EB51 E945 EA80 E706 E708 E790 E707 E7BF E718 E710 E8BB E8FD EA86")
        .Split(' ').Select(h => ((char)Convert.ToInt32(h, 16)).ToString()).ToArray();

    public static Color ParseColor(string color)
    {
        try { return (Color)ColorConverter.ConvertFromString(color); }
        catch (FormatException) { return (Color)ColorConverter.ConvertFromString(Store.DefaultColor); }
    }

    public static Brush ParseBrush(string color) => new SolidColorBrush(ParseColor(color));

    /// <summary>Nom choisi, sinon titre envoyé par le plugin Elgato.</summary>
    public static string Title(DeckButton b) => b.Label != "" || b.Action != ActionKind.Elgato ? b.Label : Elgato.TitleOf(b);

    /// <param name="hidden">Pour la tablette : l'image est laissée transparente, et son emplacement signalé.</param>
    public static UIElement Build(DeckButton b, Action<FrameworkElement>? hidden = null)
    {
        var picture = Picture(b);
        var title = Title(b);
        var fill = FillsItself(b) ? picture != null : b.ImageFill;
        var root = new Grid();
        RenderOptions.SetBitmapScalingMode(root, BitmapScalingMode.HighQuality);
        if (fill && picture == null) root.Children.Add(Symbol(b, 88));
        else if (fill)
        {
            var brush = new ImageBrush(picture) { Stretch = Stretch.UniformToFill };
            var back = new Border { CornerRadius = new CornerRadius(15), Margin = new Thickness(1.5), Background = brush };
            if (hidden != null) { back.Opacity = 0; hidden(back); }
            else if (b.Image != "") GifAnime.Play(back, Store.ImagePath(b.Image), frame => brush.ImageSource = frame);
            root.Children.Add(back);
        }

        var panel = new DockPanel { Margin = new Thickness(8), LastChildFill = !fill };
        root.Children.Add(panel);
        if (title != "")
        {
            var label = new TextBlock
            {
                Text = title, FontSize = b.FontSize, FontWeight = FontWeights.SemiBold, Foreground = ParseBrush(b.FontColor),
                FontFamily = new FontFamily(b.FontName == "" ? "Segoe UI" : b.FontName),
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = Math.Ceiling(b.FontSize * 2.8), Margin = new Thickness(0, 4, 0, 0)
            };
            if (fill) label.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 5, ShadowDepth = 0, Opacity = 1 };
            DockPanel.SetDock(label, Dock.Bottom);
            panel.Children.Add(label);
        }
        if (fill) return root;

        if (picture != null)
        {
            var image = new Image { Source = picture, MaxWidth = 62, MaxHeight = 62, Stretch = Stretch.Uniform };
            if (hidden != null) { image.Opacity = 0; hidden(image); }
            else if (b.Image != "") GifAnime.Play(image, Store.ImagePath(b.Image), frame => image.Source = frame);
            panel.Children.Add(image);
        }
        else
            panel.Children.Add(Symbol(b, 40));
        return root;
    }

    /// <summary>Un plugin Elgato dessine toujours toute la touche.</summary>
    public static bool FillsItself(DeckButton b) => b.Action == ActionKind.Elgato && b.Icon == "" && b.Image == "";

    static TextBlock Symbol(DeckButton b, double size) => new()
    {
        Text = b.Icon != "" ? b.Icon : Catalog.Glyph(b), FontFamily = Glyphs, FontSize = size,
        Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center
    };

    static ImageSource? Picture(DeckButton b)
    {
        if (b.Image != "") return LoadImage(Store.ImagePath(b.Image));
        if (b.Icon != "" || b.Target == "") return null;
        return b.Action switch
        {
            ActionKind.Launch => Native.FileIcon(b.Target),
            ActionKind.Web => SiteIcons.Cached(b.Target),
            ActionKind.Elgato => Elgato.ImageOf(b),
            _ => null
        };
    }

    public static ImageSource? LoadImage(string path)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelHeight = 256;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FileFormatException or UnauthorizedAccessException or ArgumentException
            or OverflowException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
