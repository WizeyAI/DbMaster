using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Services;
using DbMaster.Core.Connections;
using DbMaster.Core.Storage;
using Material.Icons;

namespace DbMaster.App.ViewModels;

/// <summary>Connection + database a document works against.</summary>
public sealed record DbTarget(ConnectionProfile Profile, ServerSession Server, string Database)
{
    public string Label => $"{Profile.Name} · {Database}";
}

public abstract partial class DocumentViewModel : ObservableObject
{
    private static int _seq;
    public int Id { get; } = Interlocked.Increment(ref _seq);

    [ObservableProperty] private string _title = "";
    [ObservableProperty] private string? _subtitle;
    [ObservableProperty] private MaterialIconKind _icon = MaterialIconKind.FileDocumentOutline;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isPinned;
    /// <summary>0 = first (left/top) editor pane, 1 = second pane when the editor area is split.</summary>
    [ObservableProperty] private int _pane;
    /// <summary>True for the selected tab of its pane (visible); IsActive is true only for the focused one.</summary>
    [ObservableProperty] private bool _isShown;

    public virtual IBrush? AccentBrush => null;
    public virtual string? ConnectionId => null;
    public virtual string? StatusText => null;
    public MainViewModel Main { get; set; } = null!;

    /// <summary>Return false to keep the document open.</summary>
    public virtual Task<bool> CanCloseAsync() => Task.FromResult(true);
    public virtual Task OnClosedAsync() => Task.CompletedTask;
    public virtual SavedTab? ToSavedTab() => null;
    public virtual void OnActivated() { }

    protected static IBrush? ColorOf(ConnectionProfile p)
    {
        if (!string.IsNullOrWhiteSpace(p.Color)) return Icons.Brush(p.Color);
        return p.Environment switch
        {
            EnvironmentTag.Production => Icons.Brush("#E5484D"),
            EnvironmentTag.Staging => Icons.Brush("#F5A524"),
            EnvironmentTag.Testing => Icons.Brush("#8B7CF6"),
            EnvironmentTag.Development => Icons.Brush("#30A46C"),
            _ => null,
        };
    }
}
