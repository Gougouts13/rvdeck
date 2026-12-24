using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace RVDeck;

/// <summary>Petite fenêtre qui demande un nom.</summary>
public class PromptWindow : Window
{
    readonly TextBox input = new() { MaxLength = 30 };

    PromptWindow(Window owner, string title, string value)
    {
        Native.DarkTitle(this);
        Owner = owner;
        Topmost = owner.Topmost;
        Title = title;
        Width = 340;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Segoe UI");
        Background = (Brush)FindResource("Panel");

        var ok = new Button { Content = "Valider", IsDefault = true, Style = (Style)FindResource("Primary") };
        var cancel = new Button { Content = "Annuler", IsCancel = true, Style = (Style)FindResource("Flat"), Margin = new Thickness(0, 0, 8, 0) };
        ok.Click += (_, _) => { if (input.Text.Trim() != "") DialogResult = true; };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(input);
        panel.Children.Add(buttons);
        Content = panel;
        input.Text = value;
        Loaded += (_, _) => { Activate(); input.Focus(); input.SelectAll(); };
    }

    public static string? Ask(Window owner, string title, string value)
    {
        var prompt = new PromptWindow(owner, title, value);
        return prompt.ShowDialog() == true ? prompt.input.Text.Trim() : null;
    }
}
