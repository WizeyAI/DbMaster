using DbMaster.App.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using DbMaster.App.Services;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Tools;

/// <summary>Small builders shared by the code-only Phase 5 views, so they look like the rest of the app.</summary>
public static class Ui
{
    public static IBrush Res(string key) => Application.Current?.FindResource(key) as IBrush ?? Brushes.Gray;

    public static Button Tool(MaterialIconKind icon, string? text, Action click, string? tip = null)
    {
        var b = new Button { Classes = { "tool" }, Content = IconText(icon, text) };
        if (tip != null) ToolTip.SetTip(b, tip);
        Avalonia.Automation.AutomationProperties.SetName(b, tip ?? text ?? icon.ToString());
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Primary(string text, Action click, MaterialIconKind? icon = null)
    {
        var b = new Button { Classes = { "primary" }, Content = icon is { } i ? IconText(i, text) : text, Padding = new Thickness(12, 3, 12, 4) };
        b.Click += (_, _) => click();
        return b;
    }

    public static Control IconText(MaterialIconKind icon, string? text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new AppIcon { Kind = icon, Width = 16, Height = 16 });
        if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    public static Border Toolbar(params Control[] children)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var c in children) sp.Children.Add(c);
        return new Border { Classes = { "toolbar" }, Padding = new Thickness(8, 5), Child = sp };
    }

    public static Rectangle Sep() => new() { Classes = { "vsep" } };

    public static TextBlock Label(string text, string cls = "dim") => new() { Text = text, Classes = { cls }, VerticalAlignment = VerticalAlignment.Center };

    public static Border Tile(string label, string value, IBrush? accent = null, string? sub = null)
    {
        var sp = new StackPanel { Spacing = 1 };
        sp.Children.Add(new TextBlock { Text = label, Classes = { "faint" }, FontSize = 11.5 });
        sp.Children.Add(new TextBlock { Text = value, FontSize = 19, FontWeight = FontWeight.SemiBold, Foreground = accent ?? Res("TextBrush") });
        if (sub != null) sp.Children.Add(new TextBlock { Text = sub, Classes = { "faint" }, FontSize = 11 });
        return new Border { Classes = { "card" }, Padding = new Thickness(10, 5), Margin = new Thickness(0, 0, 8, 0), MinWidth = 120, Child = sp };
    }

    public static Border Card(Control child, Thickness? margin = null) =>
        new() { Classes = { "card" }, Padding = new Thickness(10, 6), Margin = margin ?? new Thickness(0), Child = child };

    /// <summary>Two panes with a draggable splitter. Horizontal = side by side.</summary>
    public static Grid Split(Control first, Control second, bool horizontal, string sizes = "*,Auto,*")
    {
        var g = new Grid();
        if (horizontal) g.ColumnDefinitions = new ColumnDefinitions(sizes); else g.RowDefinitions = new RowDefinitions(sizes);
        var sp = new GridSplitter { ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows };
        if (horizontal) { Grid.SetColumn(sp, 1); Grid.SetColumn(second, 2); } else { Grid.SetRow(sp, 1); Grid.SetRow(second, 2); }
        g.Children.Add(first);
        g.Children.Add(sp);
        g.Children.Add(second);
        return g;
    }

    /// <summary>Sequential heat colour for a 0..100 share (one hue, light to dark), used for plan timing.</summary>
    public static Color Heat(double percent, bool dark)
    {
        var p = Math.Clamp(percent / 100.0, 0, 1);
        p = Math.Sqrt(p);
        // from a faint tint to the full reference orange
        var baseC = dark ? Color.Parse("#d95926") : Color.Parse("#eb6834");
        var bg = dark ? Color.Parse("#2a2d33") : Color.Parse("#f3f4f6");
        byte L(byte a, byte b) => (byte)(a + (b - a) * (0.15 + 0.85 * p));
        return Color.FromRgb(L(bg.R, baseC.R), L(bg.G, baseC.G), L(bg.B, baseC.B));
    }

    public static bool IsDark => Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Dark;

    public static string Ms(double ms) => ms switch
    {
        >= 60_000 => $"{ms / 60000:0.0} min",
        >= 1000 => $"{ms / 1000:0.00} s",
        >= 10 => $"{ms:0} ms",
        >= 1 => $"{ms:0.0} ms",
        _ => $"{ms:0.000} ms",
    };

    public static string Count(double v) => v switch
    {
        >= 1e9 => $"{v / 1e9:0.#}G",
        >= 1e6 => $"{v / 1e6:0.#}M",
        >= 1e4 => $"{v / 1e3:0.#}k",
        _ => v.ToString("N0"),
    };

    public static ComboBox Combo(System.Collections.IEnumerable items, object? selected, Action<object?> changed, double minWidth = 120)
    {
        var c = new ComboBox { ItemsSource = items, MinWidth = minWidth, SelectedItem = selected };
        c.SelectionChanged += (_, _) => changed(c.SelectedItem);
        return c;
    }

    public static IBrush Status(string kind) => kind switch
    {
        "add" => Icons.Brush("#3DD68C"),
        "remove" => Icons.Brush("#F26B6B"),
        "change" => Icons.Brush("#F5B547"),
        _ => Res("TextDim"),
    };
}
