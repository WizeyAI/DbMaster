using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace DbMaster.Wpf.ViewModels;

/// <summary>A one-way value converter from a lambda.</summary>
public sealed class FuncValueConverter<TIn, TOut>(Func<TIn, TOut> convert) : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is TIn v ? convert(v) : value == null && default(TIn) == null ? convert(default!) : DependencyProperty.UnsetValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public static class Converters
{
    public static readonly IValueConverter LeftMargin = new FuncValueConverter<double, Thickness>(d => new Thickness(d, 0, 0, 0));
    public static readonly IValueConverter DimOpacity = new FuncValueConverter<bool, double>(b => b ? 0.55 : 1.0);
    public static readonly IValueConverter ItalicIf = new FuncValueConverter<bool, FontStyle>(b => b ? FontStyles.Italic : FontStyles.Normal);
    public static readonly IValueConverter ChevronRotation = new FuncValueConverter<bool, Transform>(b => new RotateTransform(b ? 90 : 0));
    /// <summary>Danger brush when true; otherwise leaves the inherited foreground alone.</summary>
    public static readonly IValueConverter BoolToDanger = new FuncValueConverter<bool, object?>(b => b ? Services.Icons.Brush("#F26B6B") : DependencyProperty.UnsetValue);
    /// <summary>Danger brush when false (a failed check); otherwise leaves the inherited foreground alone.</summary>
    public static readonly IValueConverter FalseToDanger = new FuncValueConverter<bool, object?>(b => !b ? Services.Icons.Brush("#F26B6B") : DependencyProperty.UnsetValue);
    public static readonly IValueConverter Not = new FuncValueConverter<bool, bool>(b => !b);
    public static readonly IValueConverter NotZero = new FuncValueConverter<int, bool>(i => i != 0);
    public static readonly IValueConverter Visible = new FuncValueConverter<bool, Visibility>(b => b ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter Hidden = new FuncValueConverter<bool, Visibility>(b => b ? Visibility.Collapsed : Visibility.Visible);
    public static readonly IValueConverter VisibleIfSet = new FuncValueConverter<object?, Visibility>(o => o == null || o as string == "" ? Visibility.Collapsed : Visibility.Visible);
    public static readonly IValueConverter VisibleIfNotZero = new FuncValueConverter<int, Visibility>(i => i != 0 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter VisibleIfZero = new FuncValueConverter<int, Visibility>(i => i == 0 ? Visibility.Visible : Visibility.Collapsed);
}

public static class ConnectionEditorConverters
{
    public static readonly IValueConverter SavedPasswordHint = new FuncValueConverter<bool, string>(b => b ? "•••••••• (saved — type to replace)" : "");
    public static readonly IValueConverter ColorBrush = new FuncValueConverter<string, Brush>(s => string.IsNullOrEmpty(s) ? Brushes.Transparent : Services.Icons.Brush(s));
}

public static class TabConverters
{
    public static readonly IValueConverter Is0 = new FuncValueConverter<int, Visibility>(i => i == 0 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter Is1 = new FuncValueConverter<int, Visibility>(i => i == 1 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter Is2 = new FuncValueConverter<int, Visibility>(i => i == 2 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter Is3 = new FuncValueConverter<int, Visibility>(i => i == 3 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter Is4 = new FuncValueConverter<int, Visibility>(i => i == 4 ? Visibility.Visible : Visibility.Collapsed);
    public static readonly IValueConverter OneLine = new FuncValueConverter<string, string>(s => s == null ? "" : System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " "));
}
