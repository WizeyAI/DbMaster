using Avalonia;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace DbMaster.App.ViewModels;

public static class Converters
{
    public static readonly IValueConverter LeftMargin = new FuncValueConverter<double, Thickness>(d => new Thickness(d, 0, 0, 0));
    public static readonly IValueConverter DimOpacity = new FuncValueConverter<bool, double>(b => b ? 0.55 : 1.0);
    public static readonly IValueConverter ItalicIf = new FuncValueConverter<bool, FontStyle>(b => b ? FontStyle.Italic : FontStyle.Normal);
    public static readonly IValueConverter ChevronRotation = new FuncValueConverter<bool, ITransform>(b => new RotateTransform(b ? 90 : 0));
    /// <summary>Danger brush when true; otherwise leaves the inherited foreground alone (null would make text invisible).</summary>
    public static readonly IValueConverter BoolToDanger = new FuncValueConverter<bool, object?>(b => b ? Services.Icons.Brush("#F26B6B") : AvaloniaProperty.UnsetValue);
    public static readonly IValueConverter NotZero = new FuncValueConverter<int, bool>(i => i != 0);
}

public static class ConnectionEditorConverters
{
    public static readonly IValueConverter SavedPasswordHint = new FuncValueConverter<bool, string>(b => b ? "•••••••• (saved — type to replace)" : "");
    public static readonly IValueConverter ColorBrush = new FuncValueConverter<string, IBrush>(s => string.IsNullOrEmpty(s) ? Brushes.Transparent : Services.Icons.Brush(s));
}

public static class TabConverters
{
    public static readonly IValueConverter Is0 = new FuncValueConverter<int, bool>(i => i == 0);
    public static readonly IValueConverter Is1 = new FuncValueConverter<int, bool>(i => i == 1);
    public static readonly IValueConverter Is2 = new FuncValueConverter<int, bool>(i => i == 2);
    public static readonly IValueConverter Is3 = new FuncValueConverter<int, bool>(i => i == 3);
    public static readonly IValueConverter Is4 = new FuncValueConverter<int, bool>(i => i == 4);
    public static readonly IValueConverter OneLine = new FuncValueConverter<string, string>(s => s == null ? "" : System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " "));
}
