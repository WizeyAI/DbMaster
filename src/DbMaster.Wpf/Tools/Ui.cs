using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Tools;

/// <summary>Small builders shared by the code-only tool views, so they look like the rest of the app.</summary>
public static class Ui
{
    /// <summary>A palette brush as it is now (for custom drawing; elements use <see cref="UiKit.Dyn"/> to follow theme changes).</summary>
    public static Brush Res(string key) => UiKit.Res(key);

    public static Button Tool(IconKind icon, string? text, Action click, string? tip = null)
    {
        var b = new Button { Content = IconText(icon, text) }.Styled("ToolButton");
        if (tip != null) b.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(b, tip ?? text ?? icon.ToString());
        b.Click += (_, _) => click();
        return b;
    }

    public static Button Primary(string text, Action click, IconKind? icon = null)
    {
        var b = new Button { Content = icon is { } i ? IconText(i, text) : text }.Styled("PrimaryButton");
        b.Padding = new Thickness(12, 3, 12, 4);
        b.VerticalAlignment = VerticalAlignment.Center;
        b.Click += (_, _) => click();
        return b;
    }

    public static FrameworkElement IconText(IconKind icon, string? text)
    {
        var sp = new Stack { Orientation = Orientation.Horizontal, Spacing = 6 };
        sp.Children.Add(new AppIcon { Kind = icon, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center });
        if (!string.IsNullOrEmpty(text)) sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    public static Border Toolbar(params UIElement[] children)
    {
        var sp = new Stack { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var c in children)
        {
            if (c is FrameworkElement fe && fe.ReadLocalValue(FrameworkElement.VerticalAlignmentProperty) == DependencyProperty.UnsetValue)
                fe.VerticalAlignment = VerticalAlignment.Center;
            sp.Children.Add(c);
        }
        var b = new Border { Child = sp }.Styled("Toolbar");
        b.Padding = new Thickness(6, 3, 6, 3);
        return b;
    }

    public static Rectangle Sep() => new Rectangle().Styled("VSep");

    /// <summary>A label in the "dim" (default), "faint" or another TextBlock style ("dim"/"Dim" both work).</summary>
    public static TextBlock Label(string text, string cls = "dim") =>
        new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center }.Styled(StyleKey(cls));

    /// <summary>Maps the old lower-case class names to the app's style keys.</summary>
    public static string StyleKey(string cls) => cls switch
    {
        "dim" => "Dim", "faint" => "Faint", "error" => "Error", "mono" => "Mono", "h1" => "H1", "h2" => "H2", "section" => "Section",
        "card" => "Card", "chip" => "Chip", "toolbar" => "Toolbar",
        _ => cls,
    };

    public static Border Tile(string label, string value, Brush? accent = null, string? sub = null)
    {
        var sp = new Stack { Spacing = 1 };
        sp.Children.Add(new TextBlock { Text = label, FontSize = 11.5 }.Styled("Faint"));
        var v = new TextBlock { Text = value, FontSize = 18, FontWeight = FontWeights.SemiBold };
        if (accent != null) v.Foreground = accent; else v.Dyn(TextBlock.ForegroundProperty, "TextBrush");
        sp.Children.Add(v);
        if (sub != null) sp.Children.Add(new TextBlock { Text = sub, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 }.Styled("Faint"));
        var b = new Border { Child = sp }.Styled("Card");
        b.Padding = new Thickness(10, 5, 10, 5);
        b.Margin = new Thickness(0, 0, 8, 0);
        b.MinWidth = 120;
        return b;
    }

    public static Border Card(UIElement child, Thickness? margin = null)
    {
        var b = new Border { Child = child }.Styled("Card");
        b.Padding = new Thickness(10, 6, 10, 6);
        b.Margin = margin ?? new Thickness(0);
        return b;
    }

    /// <summary>Two panes with a draggable splitter. Horizontal = side by side.</summary>
    public static Grid Split(UIElement first, UIElement second, bool horizontal, string sizes = "*,Auto,*")
    {
        var g = new Grid();
        if (horizontal) g.Cols(sizes); else g.Rows(sizes);
        var sp = new GridSplitter
        {
            ResizeDirection = horizontal ? GridResizeDirection.Columns : GridResizeDirection.Rows,
            ResizeBehavior = GridResizeBehavior.PreviousAndNext,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Background = Brushes.Transparent,
            Focusable = false,
        };
        if (horizontal) sp.Width = 5; else sp.Height = 5;
        if (horizontal) { Grid.SetColumn(first, 0); Grid.SetColumn(sp, 1); Grid.SetColumn(second, 2); }
        else { Grid.SetRow(first, 0); Grid.SetRow(sp, 1); Grid.SetRow(second, 2); }
        g.Children.Add(first);
        g.Children.Add(second);
        g.Children.Add(sp); // last: the splitter stays on top of the panes' edges
        return g;
    }

    private static readonly Color HeatDark = (Color)ColorConverter.ConvertFromString("#d95926");
    private static readonly Color HeatLight = (Color)ColorConverter.ConvertFromString("#eb6834");
    private static readonly Color HeatBgDark = (Color)ColorConverter.ConvertFromString("#2a2d33");
    private static readonly Color HeatBgLight = (Color)ColorConverter.ConvertFromString("#f3f4f6");

    /// <summary>Sequential heat colour for a 0..100 share (one hue, light to dark), used for plan timing.</summary>
    public static Color Heat(double percent, bool dark)
    {
        var p = Math.Clamp(percent / 100.0, 0, 1);
        p = Math.Sqrt(p);
        // from a faint tint to the full reference orange
        var baseC = dark ? HeatDark : HeatLight;
        var bg = dark ? HeatBgDark : HeatBgLight;
        byte L(byte a, byte b) => (byte)(a + (b - a) * (0.15 + 0.85 * p));
        return Color.FromRgb(L(bg.R, baseC.R), L(bg.G, baseC.G), L(bg.B, baseC.B));
    }

    /// <summary>A frozen brush of <see cref="Heat"/>.</summary>
    public static Brush HeatBrush(double percent, bool dark)
    {
        var b = new SolidColorBrush(Heat(percent, dark));
        b.Freeze();
        return b;
    }

    public static bool IsDark => Appearance.IsDark;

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
        var c = new ComboBox { ItemsSource = items, MinWidth = minWidth, SelectedItem = selected, VerticalAlignment = VerticalAlignment.Center };
        c.SelectionChanged += (_, _) => changed(c.SelectedItem);
        return c;
    }

    public static Brush Status(string kind) => kind switch
    {
        "add" => Icons.Brush("#3DD68C"),
        "remove" => Icons.Brush("#F26B6B"),
        "change" => Icons.Brush("#F5B547"),
        _ => Res("TextDim"),
    };

    // ------------------------------------------------------------------ WPF helpers for the code-only views

    /// <summary>A read-only, selectable error line bound to a string property; hidden while the property is null.</summary>
    public static TextBox ErrorText(string path, Thickness margin)
    {
        var t = UiKit.SelectableText(null);
        t.Margin = margin;
        t.Foreground = Icons.Brush("#F26B6B");
        t.SetBinding(TextBox.TextProperty, new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay });
        t.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(path) { Converter = ViewModels.Converters.VisibleIfSet });
        return t;
    }

    /// <summary>The typeface for custom-drawn text.</summary>
    public static Typeface Typeface(bool bold = false) =>
        new(Application.Current?.TryFindResource("UiFont") as FontFamily ?? SystemFonts.MessageFontFamily, FontStyles.Normal, bold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);

    /// <summary>Underlined tab headers over pages; only the selected page is shown.</summary>
    public static DockPanel Tabs(params (string Header, UIElement Page)[] pages)
    {
        var strip = new ListBox { ItemsSource = pages.Select(p => p.Header).ToList(), SelectedIndex = 0, Margin = new Thickness(6, 2, 6, 0) }.Styled("TabStripList");
        strip.ItemTemplate = FuncTemplate.Create<string>(s => new TextBlock { Text = s, Margin = new Thickness(10, 4, 10, 4) });
        var host = new Grid();
        foreach (var (_, page) in pages) { page.Visibility = Visibility.Collapsed; host.Children.Add(page); }
        if (pages.Length > 0) pages[0].Page.Visibility = Visibility.Visible;
        strip.SelectionChanged += (_, _) =>
        {
            for (int i = 0; i < pages.Length; i++) pages[i].Page.Visibility = UiKit.Vis(i == strip.SelectedIndex);
        };
        var bar = new Border { Child = strip, BorderThickness = new Thickness(0, 0, 0, 1) }.Dyn(Border.BorderBrushProperty, "BorderBrush");
        return TopFill(bar, host);
    }

    /// <summary>Makes a list's item templates fill the row width (keeps the theme's item look).</summary>
    public static T StretchItems<T>(this T list) where T : ItemsControl
    {
        var style = new Style(typeof(ListBoxItem), Application.Current?.TryFindResource(typeof(ListBoxItem)) as Style);
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        list.ItemContainerStyle = style;
        return list;
    }

    /// <summary>Takes reused elements out of their current parents so a view can rebuild its layout around them
    /// (WPF throws when an element gets a second parent).</summary>
    public static void Detach(params UIElement[] elements)
    {
        foreach (var e in elements)
        {
            switch (LogicalTreeHelper.GetParent(e) ?? VisualTreeHelper.GetParent(e))
            {
                case Panel p: p.Children.Remove(e); break;
                case Decorator d when d.Child == e: d.Child = null; break;
                case ContentControl c when c.Content == e: c.Content = null; break;
            }
        }
    }

    /// <summary>A docked layout: <paramref name="top"/> above <paramref name="fill"/>.</summary>
    public static DockPanel TopFill(UIElement top, UIElement fill)
    {
        var d = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        d.Children.Add(top);
        d.Children.Add(fill);
        return d;
    }
}

/// <summary>A data template built by a lambda (the WPF counterpart of Avalonia's FuncDataTemplate).</summary>
public static class FuncTemplate
{
    public static DataTemplate Create<T>(Func<T?, FrameworkElement> build)
    {
        var f = new FrameworkElementFactory(typeof(FuncTemplateHost));
        f.SetValue(FuncTemplateHost.BuilderProperty, (Func<object?, FrameworkElement>)(o => build(o is T t ? t : default)));
        var dt = new DataTemplate { VisualTree = f };
        dt.Seal();
        return dt;
    }
}

/// <summary>Rebuilds its child from the builder whenever its data context changes (also when containers are recycled).</summary>
public sealed class FuncTemplateHost : Decorator
{
    public static readonly DependencyProperty BuilderProperty = DependencyProperty.Register(nameof(Builder), typeof(Func<object?, FrameworkElement>), typeof(FuncTemplateHost),
        new PropertyMetadata(null, (d, _) => ((FuncTemplateHost)d).Rebuild()));

    public Func<object?, FrameworkElement>? Builder
    {
        get => (Func<object?, FrameworkElement>?)GetValue(BuilderProperty);
        set => SetValue(BuilderProperty, value);
    }

    public FuncTemplateHost() => DataContextChanged += (_, _) => Rebuild();

    private void Rebuild() => Child = Builder is { } b && DataContext != null ? b(DataContext) : null;
}
