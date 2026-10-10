using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using Material.Icons;

namespace DbMaster.App.ViewModels;

/// <summary>
/// The object explorer. The tree is kept as a flat list of visible rows (rendered by a virtualized ListBox),
/// so expanding a schema with 10,000 tables costs one list insert instead of 10,000 visual tree items.
/// </summary>
public sealed partial class ExplorerViewModel : ObservableObject
{
    public MainViewModel Main { get; }
    public ObservableCollection<ExplorerNode> Visible { get; } = new();
    private readonly List<ExplorerNode> _roots = new();

    [ObservableProperty] private string _filter = "";
    [ObservableProperty] private ExplorerNode? _selected;

    public ExplorerViewModel(MainViewModel main)
    {
        Main = main;
        AppServices.Servers.Changed += id => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            foreach (var r in _roots.Where(r => r.Profile.Id == id)) r.IsConnected = AppServices.Servers.IsOpen(id);
        });
    }

    public void LoadConnections()
    {
        _roots.Clear();
        var profiles = AppServices.Connections.Profiles
            .OrderBy(p => p.Group ?? "", StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var p in profiles) _roots.Add(MakeConnectionNode(p));
        Rebuild();
    }

    private ExplorerNode MakeConnectionNode(ConnectionProfile p) => new(this, null, NodeType.Connection, p, p.Name, MaterialIconKind.ServerNetwork, ExplorerNode.ConnectionBrush(p) ?? Icons.Brush("#4F8CFF"))
    {
        Detail = string.IsNullOrEmpty(p.Group) ? $"{p.Host}:{p.Port}" : $"{p.Group} · {p.Host}",
        Loader = ExplorerLoaders.LoadServerAsync,
        IsConnected = AppServices.Servers.IsOpen(p.Id),
    };

    public void AddOrUpdateConnection(ConnectionProfile p)
    {
        var existing = _roots.FirstOrDefault(r => r.Profile.Id == p.Id);
        if (existing != null)
        {
            var i = _roots.IndexOf(existing);
            _roots[i] = MakeConnectionNode(p);
        }
        else _roots.Add(MakeConnectionNode(p));
        Rebuild();
    }

    public void RemoveConnection(string id)
    {
        _roots.RemoveAll(r => r.Profile.Id == id);
        Rebuild();
    }

    public IEnumerable<ExplorerNode> Roots => _roots;

    partial void OnFilterChanged(string value) => Rebuild();

    /// <summary>Rebuilds the visible list from the (partially loaded) tree, honoring expansion and the filter.</summary>
    public void Rebuild()
    {
        var list = new List<ExplorerNode>();
        var f = Filter?.Trim();
        if (string.IsNullOrEmpty(f))
        {
            foreach (var r in _roots) AddVisible(r, list);
        }
        else
        {
            foreach (var r in _roots) AddFiltered(r, list, f);
        }
        Visible.Clear();
        foreach (var n in list) Visible.Add(n);
    }

    private static void AddVisible(ExplorerNode n, List<ExplorerNode> list)
    {
        list.Add(n);
        if (n.IsExpanded && n.Children != null)
            foreach (var c in n.Children) AddVisible(c, list);
    }

    private static bool AddFiltered(ExplorerNode n, List<ExplorerNode> list, string f)
    {
        bool self = n.Type is NodeType.Object or NodeType.Connection or NodeType.Database && n.Label.Contains(f, StringComparison.OrdinalIgnoreCase);
        var sub = new List<ExplorerNode>();
        bool any = false;
        if (n.Children != null)
            foreach (var c in n.Children) any |= AddFiltered(c, sub, f);
        if (self || any)
        {
            list.Add(n);
            if (any) list.AddRange(sub);
            else if (self && n.IsExpanded && n.Children != null) foreach (var c in n.Children) AddVisible(c, list);
            return true;
        }
        return false;
    }

    [RelayCommand]
    public async Task ToggleAsync(ExplorerNode? node)
    {
        if (node == null || !node.CanExpand) return;
        if (node.IsExpanded) Collapse(node);
        else await ExpandAsync(node);
    }

    public void Collapse(ExplorerNode node)
    {
        node.IsExpanded = false;
        int i = Visible.IndexOf(node);
        if (i < 0) return;
        int j = i + 1;
        while (j < Visible.Count && Visible[j].Depth > node.Depth) j++;
        for (int k = j - 1; k > i; k--) Visible.RemoveAt(k);
    }

    public async Task ExpandAsync(ExplorerNode node, bool reload = false)
    {
        if (!node.CanExpand) return;
        if (node.IsExpanded && !reload) return;
        if (node.IsExpanded) Collapse(node);
        node.IsExpanded = true;
        if (node.Children == null || reload)
        {
            var placeholder = new ExplorerNode(this, node, NodeType.Placeholder, node.Profile, "Loading…", MaterialIconKind.TimerSand) { CanExpand = false };
            node.Children = new List<ExplorerNode> { placeholder };
            InsertChildren(node);
            node.IsLoading = true;
            try
            {
                node.Children = node.Loader != null ? await node.Loader(node) : new List<ExplorerNode>();
                if (node.Children == null) { node.IsExpanded = false; node.Children = null; Collapse(node); return; }
            }
            catch (Exception ex)
            {
                node.Children = new List<ExplorerNode>
                {
                    new(this, node, NodeType.Message, node.Profile, ex.Message, MaterialIconKind.AlertCircleOutline, Icons.Brush("#F26B6B")) { CanExpand = false },
                };
            }
            finally { node.IsLoading = false; }
            if (!node.IsExpanded) return;
            Collapse(node);
            node.IsExpanded = true;
        }
        if (!string.IsNullOrWhiteSpace(Filter)) { Rebuild(); return; }
        InsertChildren(node);
    }

    private void InsertChildren(ExplorerNode node)
    {
        int i = Visible.IndexOf(node);
        if (i < 0 || node.Children == null) return;
        var add = new List<ExplorerNode>();
        foreach (var c in node.Children) AddVisible(c, add);
        for (int k = 0; k < add.Count; k++) Visible.Insert(i + 1 + k, add[k]);
    }

    public async Task RefreshAsync(ExplorerNode node)
    {
        var target = node;
        while (target.Type is NodeType.Placeholder or NodeType.Message && target.Parent != null) target = target.Parent;
        if (target.Server != null && target.Database != null) AppServices.Caches.Invalidate(target.Server, target.Database);
        if (target.IsExpanded) await ExpandAsync(target, reload: true);
        else target.Children = null;
    }

    /// <summary>Refreshes the folder that lists objects of a schema after DDL.</summary>
    public async Task RefreshSchemaAsync(string profileId, string database, string? schema)
    {
        foreach (var n in AllLoaded().Where(n => n.Profile.Id == profileId && n.Database == database && n.IsExpanded).ToList())
        {
            if ((schema != null && n.Type == NodeType.Object && n.Object?.Kind == ObjectKind.Schema && n.Object.Name == schema) ||
                (schema == null && n.Type == NodeType.Database))
            {
                await ExpandAsync(n, reload: true);
                return;
            }
        }
    }

    public IEnumerable<ExplorerNode> AllLoaded()
    {
        var stack = new Stack<ExplorerNode>(_roots);
        while (stack.Count > 0)
        {
            var n = stack.Pop();
            yield return n;
            if (n.Children != null) foreach (var c in n.Children) stack.Push(c);
        }
    }

    public async Task DisconnectAsync(ExplorerNode node)
    {
        var root = node;
        while (root.Parent != null) root = root.Parent;
        Collapse(root);
        root.Children = null;
        await AppServices.Servers.CloseAsync(root.Profile.Id);
        root.IsConnected = false;
    }

    /// <summary>Reveals a relation in the tree (used by "go to object").</summary>
    public async Task RevealAsync(ConnectionProfile profile, string database, string schema, string name)
    {
        var root = _roots.FirstOrDefault(r => r.Profile.Id == profile.Id);
        if (root == null) return;
        await ExpandAsync(root);
        var db = root.Children?.FirstOrDefault(c => c.Type == NodeType.Database && c.Database == database);
        if (db == null) return;
        await ExpandAsync(db);
        var sch = db.Children?.FirstOrDefault(c => c.Object?.Kind == ObjectKind.Schema && c.Object.Name == schema);
        if (sch == null) return;
        await ExpandAsync(sch);
        foreach (var folder in sch.Children ?? new())
        {
            if (folder.Type != NodeType.Folder) continue;
            if (folder.Children == null) continue;
            var hit = folder.Children.FirstOrDefault(c => c.Object?.Name == name);
            if (hit != null) { await ExpandAsync(folder); Selected = hit; return; }
        }
        foreach (var folder in sch.Children ?? new())
        {
            if (folder.Type != NodeType.Folder || folder.FolderKind is not ("tables" or "views" or "matviews" or "foreign")) continue;
            await ExpandAsync(folder);
            var hit = folder.Children?.FirstOrDefault(c => c.Object?.Name == name);
            if (hit != null) { Selected = hit; return; }
            Collapse(folder);
        }
    }
}
