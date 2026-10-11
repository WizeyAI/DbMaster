using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Completion;
using DbMaster.Core.Connections;
using Material.Icons;

namespace DbMaster.App.ViewModels;

public sealed record PaletteItem(string Title, string? Subtitle, MaterialIconKind Icon, Func<Task> Run, string? Gesture = null, int Rank = 0)
{
    public Avalonia.Media.IBrush IconBrush { get; init; } = Icons.Brush("#8A93A3");
    /// <summary>When set (e.g. "Tools"), the command also appears in that menu of the menu bar.</summary>
    public string? Menu { get; init; }
}

/// <summary>Ctrl+K: jump to any table/view/function in connected databases, any connection, or any command.</summary>
public sealed partial class CommandPaletteViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private Func<ConnectionProfile, Task>? _connectionPicker;
    public ObservableCollection<PaletteItem> Items { get; } = new();
    [ObservableProperty] private bool _isOpen;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private PaletteItem? _selected;
    [ObservableProperty] private string _placeholder = "Search tables, views, functions, connections… (type > for commands)";

    public CommandPaletteViewModel(MainViewModel main) => _main = main;

    /// <summary>Extra commands contributed by later phases.</summary>
    public static List<Func<MainViewModel, IEnumerable<PaletteItem>>> CommandProviders { get; } = new();

    public void Open(string prefix)
    {
        _connectionPicker = null;
        Placeholder = "Search tables, views, functions, connections… (type > for commands)";
        Query = prefix;
        IsOpen = true;
        Refresh();
    }

    public void OpenConnectionPicker(Func<ConnectionProfile, Task> onPick)
    {
        _connectionPicker = onPick;
        Placeholder = "Choose a connection…";
        Query = "";
        IsOpen = true;
        Refresh();
    }

    partial void OnQueryChanged(string value) => Refresh();

    [RelayCommand] public void Close() { IsOpen = false; _connectionPicker = null; }

    [RelayCommand]
    public async Task ExecuteAsync(PaletteItem? item)
    {
        item ??= Selected;
        if (item == null) return;
        IsOpen = false;
        _connectionPicker = null;
        await item.Run();
    }

    public void Move(int delta)
    {
        if (Items.Count == 0) return;
        int i = Selected == null ? -1 : Items.IndexOf(Selected);
        Selected = Items[Math.Clamp(i + delta, 0, Items.Count - 1)];
    }

    private IEnumerable<PaletteItem> Commands()
    {
        yield return new("New query", "Open a SQL editor tab", MaterialIconKind.CodeTags, () => { _main.NewQuery(); return Task.CompletedTask; }, "Ctrl+T");
        yield return new("New connection", null, MaterialIconKind.PowerPlug, _main.NewConnectionAsync, "Ctrl+Shift+N");
        yield return new("Open SQL file", null, MaterialIconKind.FolderOpen, () => _main.OpenFileCommand.ExecuteAsync(null), "Ctrl+O");
        yield return new("Query history", null, MaterialIconKind.History, () => { _main.OpenHistory(); return Task.CompletedTask; }, "Ctrl+Shift+H");
        yield return new("Toggle theme", "Switch light / dark", MaterialIconKind.ThemeLightDark, () => { _main.ToggleThemeCommand.Execute(null); return Task.CompletedTask; });
        yield return new("Toggle explorer", null, MaterialIconKind.ViewList, () => { _main.ToggleExplorerCommand.Execute(null); return Task.CompletedTask; }, "Ctrl+B");
        yield return new("Close all tabs", null, MaterialIconKind.Close, () => _main.CloseAllCommand.ExecuteAsync(null));
        yield return new("Reopen closed tab", null, MaterialIconKind.Undo, () => { _main.ReopenClosedCommand.Execute(null); return Task.CompletedTask; }, "Ctrl+Shift+T");
        yield return new("Settings", null, MaterialIconKind.Cog, () => _main.OpenSettingsCommand.ExecuteAsync(null), "Ctrl+,");
        yield return new("About DbMaster", null, MaterialIconKind.InformationOutline, () => _main.AboutCommand.ExecuteAsync(null));
        foreach (var provider in CommandProviders)
            foreach (var item in provider(_main)) yield return item;
    }

    private void Refresh()
    {
        var q = Query ?? "";
        var results = new List<(PaletteItem item, int score)>();

        if (_connectionPicker != null)
        {
            foreach (var p in AppServices.Connections.Profiles)
            {
                var s = q.Length == 0 ? 500 : CompletionEngine.Score(p.Name, q);
                if (s > 0) results.Add((new PaletteItem(p.Name, p.Describe(), MaterialIconKind.ServerNetwork, () => _connectionPicker!(p)) { IconBrush = Icons.Brush("#4F8CFF") }, s));
            }
        }
        else if (q.StartsWith('>'))
        {
            var cq = q[1..].Trim();
            foreach (var c in Commands())
            {
                var s = cq.Length == 0 ? 500 : CompletionEngine.Score(c.Title, cq);
                if (s > 0) results.Add((c, s));
            }
        }
        else
        {
            foreach (var c in Commands())
            {
                var s = q.Length == 0 ? 0 : CompletionEngine.Score(c.Title, q);
                if (s >= 400 || q.Length == 0) results.Add((c, q.Length == 0 ? 300 : s - 300));
            }
            foreach (var p in AppServices.Connections.Profiles)
            {
                var s = q.Length == 0 ? 200 : CompletionEngine.Score(p.Name, q);
                if (s > 0)
                    results.Add((new PaletteItem(p.Name, (AppServices.Servers.IsOpen(p.Id) ? "connected · " : "") + p.Describe(), MaterialIconKind.ServerNetwork,
                        async () => { var n = _main.Explorer.Roots.FirstOrDefault(r => r.Profile.Id == p.Id); if (n != null) { _main.Explorer.Selected = n; await _main.Explorer.ExpandAsync(n); } })
                    { IconBrush = Icons.Brush("#4F8CFF") }, s - 50));
            }
            if (q.Length > 0)
            {
                foreach (var server in AppServices.Servers.All)
                {
                    foreach (var db in DatabasesOf(server))
                    {
                        var cache = AppServices.Caches.TryGet(server, db);
                        if (cache == null) continue;
                        var target = new DbTarget(server.Profile, server, db);
                        foreach (var r in cache.Relations)
                        {
                            if (r.Schema is "pg_catalog" && !q.StartsWith("pg_")) continue;
                            var s = CompletionEngine.Score(r.Name, q);
                            if (s <= 0) continue;
                            var kind = r.Kind switch { 'v' => ObjectKind.View, 'm' => ObjectKind.MaterializedView, 'f' => ObjectKind.ForeignTable, 'p' => ObjectKind.PartitionedTable, _ => ObjectKind.Table };
                            var obj = new DbObject(kind, r.Schema, r.Name, r.Oid);
                            results.Add((new PaletteItem(r.Name, $"{r.KindName} · {r.Schema} · {db} · {server.Profile.Name}", Icons.For(kind), () => _main.OpenTableAsync(target, obj)) { IconBrush = Icons.Tint(kind) }, s));
                        }
                        foreach (var f in cache.Functions.Where(f => f.Schema is not ("pg_catalog" or "information_schema")))
                        {
                            var s = CompletionEngine.Score(f.Name, q);
                            if (s <= 0) continue;
                            var kind = f.Kind == 'p' ? ObjectKind.Procedure : ObjectKind.Function;
                            results.Add((new PaletteItem($"{f.Name}({f.Args})", $"{kind.ToString().ToLowerInvariant()} · {f.Schema} · {db}", Icons.For(kind),
                                async () =>
                                {
                                    var routines = await new CatalogService(server, db).ListRoutinesAsync(f.Schema);
                                    var o = routines.FirstOrDefault(x => x.Name == f.Name && x.Arguments == f.Args);
                                    if (o != null) await _main.OpenObjectAsync(target, o);
                                }) { IconBrush = Icons.Tint(kind) }, s - 20));
                        }
                    }
                }
            }
        }
        Items.Clear();
        foreach (var (item, _) in results.OrderByDescending(r => r.score).ThenBy(r => r.item.Title.Length).Take(80)) Items.Add(item);
        Selected = Items.FirstOrDefault();
    }

    private static IEnumerable<string> DatabasesOf(ServerSession server) => AppServices.Caches.DatabasesFor(server.Profile.Id);
}
