using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace DbMaster.Wpf.Services;

/// <summary>Small helpers for views built in code: resources, styles, grid definitions, bindings, windows.</summary>
public static class UiKit
{
    /// <summary>A brush from the current palette (falls back to grey so a typo never crashes a view).</summary>
    public static Brush Res(string key) => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    public static Color ResColor(string key, Color fallback) => Application.Current?.TryFindResource(key) is Color c ? c : fallback;

    public static Style? Style(string key) => Application.Current?.TryFindResource(key) as Style;

    /// <summary>Applies an app style by key (Styles/Controls.xaml), e.g. "ToolButton", "Dim", "Card".</summary>
    public static T Styled<T>(this T e, string key) where T : FrameworkElement
    {
        if (Style(key) is { } s) e.Style = s;
        return e;
    }

    /// <summary>Binds a property to a palette resource so it follows theme and accent changes.</summary>
    public static T Dyn<T>(this T e, DependencyProperty p, string key) where T : FrameworkElement
    {
        e.SetResourceReference(p, key);
        return e;
    }

    public static TextBlock Text(string? text, string? style = null, double? size = null, bool wrap = false)
    {
        var t = new TextBlock { Text = text ?? "", VerticalAlignment = VerticalAlignment.Center };
        if (style != null) t.Styled(style);
        if (size != null) t.FontSize = size.Value;
        if (wrap) t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    /// <summary>Selectable, read-only text (WPF's TextBlock cannot be selected).</summary>
    public static TextBox SelectableText(string? text, bool mono = false, bool wrap = true)
    {
        var t = new TextBox
        {
            Text = text ?? "", IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0),
            MinHeight = 0, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        };
        t.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        if (mono) t.SetResourceReference(Control.FontFamilyProperty, "MonoFont");
        return t;
    }

    /// <summary>"*,Auto,120,2*" → column definitions.</summary>
    public static Grid Cols(this Grid g, string spec)
    {
        g.ColumnDefinitions.Clear();
        foreach (var l in Parse(spec)) g.ColumnDefinitions.Add(new ColumnDefinition { Width = l });
        return g;
    }

    public static Grid Rows(this Grid g, string spec)
    {
        g.RowDefinitions.Clear();
        foreach (var l in Parse(spec)) g.RowDefinitions.Add(new RowDefinition { Height = l });
        return g;
    }

    public static GridLength Length(string s)
    {
        s = s.Trim();
        if (s.Equals("Auto", StringComparison.OrdinalIgnoreCase)) return GridLength.Auto;
        if (s.EndsWith('*')) return new GridLength(s.Length == 1 ? 1 : double.Parse(s[..^1], CultureInfo.InvariantCulture), GridUnitType.Star);
        return new GridLength(double.Parse(s, CultureInfo.InvariantCulture));
    }

    private static IEnumerable<GridLength> Parse(string spec) => spec.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Length);

    public static T At<T>(this T e, int row = 0, int col = 0, int rowSpan = 1, int colSpan = 1) where T : UIElement
    {
        Grid.SetRow(e, row);
        Grid.SetColumn(e, col);
        if (rowSpan > 1) Grid.SetRowSpan(e, rowSpan);
        if (colSpan > 1) Grid.SetColumnSpan(e, colSpan);
        return e;
    }

    public static T Docked<T>(this T e, Dock dock) where T : UIElement
    {
        DockPanel.SetDock(e, dock);
        return e;
    }

    public static T Bind<T>(this T e, DependencyProperty p, string path, object? source = null, IValueConverter? converter = null, BindingMode mode = BindingMode.Default) where T : FrameworkElement
    {
        var b = new Binding(path) { Mode = mode, Converter = converter };
        if (source != null) b.Source = source;
        e.SetBinding(p, b);
        return e;
    }

    public static T Tip<T>(this T e, string? tip) where T : FrameworkElement
    {
        e.ToolTip = tip;
        if (tip != null) System.Windows.Automation.AutomationProperties.SetName(e, tip);
        return e;
    }

    /// <summary>Font, colours and rendering options every window of the app shares.</summary>
    public static T PrepareWindow<T>(T w) where T : Window
    {
        w.FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        w.FontSize = 13;
        w.SetResourceReference(Control.BackgroundProperty, "Bg1");
        w.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        w.UseLayoutRounding = true;
        w.SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(w, TextFormattingMode.Display);
        return w;
    }

    public static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}

public static class UiKitEvents
{
    /// <summary>Runs <paramref name="changed"/> whenever a checkbox or toggle is checked or unchecked.</summary>
    public static T OnToggled<T>(this T b, Action<bool> changed) where T : System.Windows.Controls.Primitives.ToggleButton
    {
        b.Checked += (_, _) => changed(true);
        b.Unchecked += (_, _) => changed(false);
        return b;
    }

    /// <summary>Makes a button open a menu below it (the WPF counterpart of a button flyout).</summary>
    public static T DropDown<T>(this T b, System.Windows.Controls.ContextMenu menu) where T : System.Windows.Controls.Primitives.ButtonBase
    {
        b.Click += (_, _) =>
        {
            menu.PlacementTarget = b;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        };
        return b;
    }
}
