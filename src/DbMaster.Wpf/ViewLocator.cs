using System.Windows;
using System.Windows.Controls;
using DbMaster.Wpf.ViewModels;
using DbMaster.Wpf.Views;

namespace DbMaster.Wpf;

/// <summary>Maps document view models to views. Feature modules register their own documents.</summary>
public sealed class ViewLocator
{
    private static readonly Dictionary<Type, Func<FrameworkElement>> Map = new()
    {
        [typeof(QueryDocumentViewModel)] = () => new QueryDocumentView(),
        [typeof(TableDocumentViewModel)] = () => new TableDocumentView(),
        [typeof(ObjectDocumentViewModel)] = () => new ObjectDocumentView(),
        [typeof(HistoryDocumentViewModel)] = () => new HistoryDocumentView(),
    };

    public static void Register<TVm>(Func<FrameworkElement> factory) => Map[typeof(TVm)] = factory;

    public FrameworkElement Build(object? param)
    {
        FrameworkElement view = new TextBlock { Text = "No view for " + param?.GetType().Name };
        for (var t = param?.GetType(); t != null; t = t.BaseType)
            if (Map.TryGetValue(t, out var f)) { view = f(); break; }
        view.DataContext = param;
        return view;
    }
}
