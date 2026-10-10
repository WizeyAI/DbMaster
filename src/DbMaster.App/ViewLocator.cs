using Avalonia.Controls;
using Avalonia.Controls.Templates;
using DbMaster.App.ViewModels;
using DbMaster.App.Views;

namespace DbMaster.App;

/// <summary>Maps document view models to views. Later phases register their own documents.</summary>
public sealed class ViewLocator : IDataTemplate
{
    private static readonly Dictionary<Type, Func<Control>> Map = new()
    {
        [typeof(QueryDocumentViewModel)] = () => new QueryDocumentView(),
        [typeof(TableDocumentViewModel)] = () => new TableDocumentView(),
        [typeof(ObjectDocumentViewModel)] = () => new ObjectDocumentView(),
        [typeof(HistoryDocumentViewModel)] = () => new HistoryDocumentView(),
    };

    public static void Register<TVm>(Func<Control> factory) => Map[typeof(TVm)] = factory;

    public Control? Build(object? param)
    {
        for (var t = param?.GetType(); t != null; t = t.BaseType)
            if (Map.TryGetValue(t, out var f)) return f();
        return new TextBlock { Text = "No view for " + param?.GetType().Name };
    }

    public bool Match(object? data) => data is DocumentViewModel;
}
