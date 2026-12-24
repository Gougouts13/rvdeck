using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace RVDeck;

/// <summary>Pastilles de couleur et code couleur libre (#RRVVBB).</summary>
public class ColorPicker : UserControl
{
    static readonly string[] Palette =
    {
        "#2A303B", "#0B0D11", "#5A6475", "#FFFFFF", "#A8323E", "#B4541A", "#FFB02E", "#8A6A00",
        "#1E7F63", "#0F7490", "#1F5FBF", "#4B4FC4", "#6B3FA0", "#A8367A"
    };

    readonly ListBox swatches = new();
    readonly TextBox code = new() { Width = 92, MaxLength = 7, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 0) };
    bool updating;
    string value = Store.DefaultColor;

    public event Action? ColorChanged;

    public ColorPicker()
    {
        swatches.Style = (Style)Application.Current.FindResource("Chips");
        swatches.ItemContainerStyle = (Style)Application.Current.FindResource("SwatchItem");
        swatches.ItemsSource = Palette;
        AutomationProperties.SetName(swatches, "Couleur");
        AutomationProperties.SetName(code, "Code couleur");
        code.ToolTip = "Code couleur, par exemple #FF8800";
        var panel = new StackPanel();
        panel.Children.Add(swatches);
        panel.Children.Add(code);
        Content = panel;
        swatches.SelectionChanged += (_, _) => { if (swatches.SelectedItem is string color) Set(color); };
        code.TextChanged += (_, _) => { if (Regex.IsMatch(code.Text, "^#[0-9A-Fa-f]{6}$")) Set(code.Text); };
        Value = value;
    }

    public string Value
    {
        get => value;
        set
        {
            this.value = value;
            updating = true;
            swatches.SelectedItem = Palette.FirstOrDefault(c => c.Equals(value, StringComparison.OrdinalIgnoreCase));
            if (!code.Text.Equals(value, StringComparison.OrdinalIgnoreCase)) code.Text = value;
            updating = false;
        }
    }

    void Set(string color)
    {
        if (updating) return;
        Value = color;
        ColorChanged?.Invoke();
    }
}
