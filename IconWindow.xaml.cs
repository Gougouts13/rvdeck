using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RVDeck;

/// <summary>Créateur d'icônes : fond en dégradé, texte ou symbole, dessin à main levée.</summary>
public partial class IconWindow : Window
{
    const string Upper = "Haut du fond", Lower = "Bas du fond", Front = "Texte ou symbole", Pen = "Crayon";
    const string Rounded = "Carré arrondi", Round = "Rond", NoBack = "Aucun";

    readonly Dictionary<string, string> colors = new()
    {
        [Upper] = "#4B4FC4", [Lower] = "#A8367A", [Front] = "#FFFFFF", [Pen] = "#FFB02E"
    };
    readonly bool ready;

    /// <summary>Nom du fichier créé dans data\images.</summary>
    public string Result { get; private set; } = "";

    public IconWindow()
    {
        InitializeComponent();
        Native.DarkTitle(this);
        Shapes.ItemsSource = new[] { Rounded, Round, NoBack };
        Targets.ItemsSource = colors.Keys.ToList();
        Symbols.ItemsSource = KeyFace.Icons;
        ready = true;
        Shapes.SelectedIndex = 0;
        Targets.SelectedIndex = 0;
        Symbols.SelectedItem = "\uE734";
        Colors.ColorChanged += () => { colors[(string)Targets.SelectedItem] = Colors.Value; Draw(); };
        Draw();
    }

    void Draw()
    {
        if (!ready) return;
        Back.CornerRadius = new CornerRadius((string?)Shapes.SelectedItem == Round ? 128 : 52);
        Back.Background = (string?)Shapes.SelectedItem == NoBack ? null
            : new LinearGradientBrush(KeyFace.ParseColor(colors[Upper]), KeyFace.ParseColor(colors[Lower]), 90);

        var letters = Letters.Text.Trim();
        Symbol.Text = letters != "" ? letters : Symbols.SelectedItem as string ?? "";
        Symbol.FontFamily = letters != "" ? new FontFamily("Segoe UI") : KeyFace.Glyphs;
        Symbol.FontWeight = letters != "" ? FontWeights.Bold : FontWeights.Normal;
        Symbol.FontSize = SymbolSize.Value;
        Symbol.Foreground = KeyFace.ParseBrush(colors[Front]);

        Ink.DefaultDrawingAttributes = new DrawingAttributes
        {
            Color = KeyFace.ParseColor(colors[Pen]), Width = PenSize.Value, Height = PenSize.Value, FitToCurve = true
        };
        Ink.EraserShape = new EllipseStylusShape(PenSize.Value + 6, PenSize.Value + 6);
        var mode = Eraser.IsChecked == true ? InkCanvasEditingMode.EraseByPoint : InkCanvasEditingMode.Ink;
        Ink.EditingMode = InkCanvasEditingMode.None; // force la prise en compte de la nouvelle taille de gomme
        Ink.EditingMode = mode;
    }

    void Shape_Changed(object sender, SelectionChangedEventArgs e) => Draw();
    void Letters_Changed(object sender, TextChangedEventArgs e) => Draw();
    void Size_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => Draw();
    void Pen_Changed(object sender, RoutedPropertyChangedEventArgs<double> e) => Draw();
    void Eraser_Click(object sender, RoutedEventArgs e) => Draw();
    void ClearInk_Click(object sender, RoutedEventArgs e) => Ink.Strokes.Clear();

    void Target_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (Targets.SelectedItem is string target) Colors.Value = colors[target];
    }

    void Symbol_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (ready && Symbols.SelectedItem != null) Letters.Text = "";
        Draw();
    }

    void Save_Click(object sender, RoutedEventArgs e)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(Art) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 256, 256) }, null, new Rect(0, 0, 256, 256));
        var bitmap = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(bitmap) } };
        try
        {
            var name = Store.NewImageName(".png");
            using (var file = File.Create(Store.ImagePath(name))) encoder.Save(file);
            Result = name;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Error.Text = "Enregistrement impossible : " + ex.Message; }
    }
}
