using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using Material.Icons;

namespace DbMaster.App.ViewModels;

public enum NodeType { Connection, Database, Folder, Object, Placeholder, Message }

public sealed partial class ExplorerNode : ObservableObject
{
    public ExplorerViewModel Owner { get; }
    public ExplorerNode? Parent { get; }
    public NodeType Type { get; }
    public int Depth { get; }
    public ConnectionProfile Profile { get; }
    public string? Database { get; init; }
    public DbObject? Object { get; init; }
    /// <summary>For folders: what they contain ("tables", "views", "columns", ...).</summary>
    public string? FolderKind { get; init; }
    public string? SchemaName { get; init; }

    [ObservableProperty] private string _label;
    [ObservableProperty] private string? _detail;
    [ObservableProperty] private bool _isExpanded;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isConnected;
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private MaterialIconKind _icon;
    [ObservableProperty] private IBrush _iconBrush;
    [ObservableProperty] private bool _isDim;

    public bool CanExpand { get; init; } = true;
    public List<ExplorerNode>? Children { get; set; }
    public Func<ExplorerNode, Task<List<ExplorerNode>>>? Loader { get; init; }

    public double Indent => 6 + Depth * 14;
    public bool ShowChevron => CanExpand;
    public bool IsMessage => Type is NodeType.Message or NodeType.Placeholder;
    public IBrush? AccentBrush => Type == NodeType.Connection ? ConnectionBrush(Profile) : null;

    public ExplorerNode(ExplorerViewModel owner, ExplorerNode? parent, NodeType type, ConnectionProfile profile, string label, MaterialIconKind icon, IBrush? iconBrush = null)
    {
        Owner = owner;
        Parent = parent;
        Type = type;
        Depth = parent == null ? 0 : parent.Depth + 1;
        Profile = profile;
        _label = label;
        _icon = icon;
        _iconBrush = iconBrush ?? Icons.Brush("#8A93A3");
    }

    public static IBrush? ConnectionBrush(ConnectionProfile p) =>
        !string.IsNullOrWhiteSpace(p.Color) ? Icons.Brush(p.Color) :
        p.Environment == EnvironmentTag.Production ? Icons.Brush("#E5484D") : null;

    public ServerSession? Server => AppServices.Servers.Get(Profile.Id);
    public DbTarget? Target => Server is { } s ? new DbTarget(Profile, s, Database ?? Profile.Database) : null;
    public CatalogService? Catalog => Server is { } s ? new CatalogService(s, Database ?? Profile.Database) : null;

    public IEnumerable<ExplorerNode> Ancestors()
    {
        for (var p = Parent; p != null; p = p.Parent) yield return p;
    }

    public string Path => string.Join(" / ", Ancestors().Reverse().Select(a => a.Label).Append(Label));
}
