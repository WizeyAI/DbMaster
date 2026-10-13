using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace DbMaster.Wpf.Admin;

/// <summary>Item templates and panels built in code (WPF has no FuncDataTemplate). Used by the Admin and Polish views.</summary>
internal static class CodeTemplate
{
    /// <summary>A template that builds each item's element with <paramref name="build"/>; the element's DataContext is the item.</summary>
    public static DataTemplate For<T>(Func<T, FrameworkElement> build)
    {
        var f = new FrameworkElementFactory(typeof(ContentPresenter));
        f.SetBinding(ContentPresenter.ContentProperty, new Binding { Converter = new BuildConverter<T>(build) });
        var t = new DataTemplate { VisualTree = f };
        t.Seal();
        return t;
    }

    /// <summary>An items panel of the given type with optional property values (e.g. UniformGrid with Columns = 4).</summary>
    public static ItemsPanelTemplate Panel<TPanel>(params (DependencyProperty p, object v)[] values) where TPanel : Panel
    {
        var f = new FrameworkElementFactory(typeof(TPanel));
        foreach (var (p, v) in values) f.SetValue(p, v);
        var t = new ItemsPanelTemplate(f);
        t.Seal();
        return t;
    }

    private sealed class BuildConverter<T>(Func<T, FrameworkElement> build) : IValueConverter
    {
        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is not T item) return null;
            var e = build(item);
            e.DataContext = item;
            return e;
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
