using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Storage;

namespace DbMaster.App.Tools;

/// <summary>Connection → database → schema (→ table) selection used by the compare tools. Connects on demand.</summary>
public sealed partial class EndpointVm : ObservableObject
{
    public const string AllSchemas = "(all schemas)";
    private string? _pendingDb, _pendingSchema, _pendingTable;
    private readonly bool _withTables, _allowAllSchemas;

    public string Caption { get; }
    public List<ConnectionProfile> Profiles => AppServices.Connections.Profiles;
    public ServerSession? Server { get; private set; }

    [ObservableProperty] private ConnectionProfile? _profile;
    [ObservableProperty] private List<string> _databases = new();
    [ObservableProperty] private string? _database;
    [ObservableProperty] private List<string> _schemas = new();
    [ObservableProperty] private string? _schema;
    [ObservableProperty] private List<string> _tables = new();
    [ObservableProperty] private string? _table;
    [ObservableProperty] private string? _status;

    public event Action? Changed;

    public EndpointVm(string caption, bool withTables, bool allowAllSchemas)
    {
        Caption = caption;
        _withTables = withTables;
        _allowAllSchemas = allowAllSchemas;
    }

    public bool WithTables => _withTables;
    public DbTarget? Target => Profile != null && Server != null && Database != null ? new DbTarget(Profile, Server, Database) : null;
    public IReadOnlyList<string> SelectedSchemas => Schema == AllSchemas ? Schemas.Where(s => s != AllSchemas).ToList() : Schema != null ? new[] { Schema } : Array.Empty<string>();
    public string Display => $"{Profile?.Name} · {Database}{(Schema != null && Schema != AllSchemas ? "." + Schema : "")}{(Table != null ? "." + Table : "")}";

    public void Init(DbTarget? t, string? schema = null, string? table = null)
    {
        if (t == null) return;
        _pendingDb = t.Database;
        _pendingSchema = schema;
        _pendingTable = table;
        if (Profile?.Id == t.Profile.Id) _ = LoadDatabasesAsync();
        else Profile = Profiles.FirstOrDefault(p => p.Id == t.Profile.Id) ?? t.Profile;
    }

    partial void OnProfileChanged(ConnectionProfile? value) { if (value != null) _ = LoadDatabasesAsync(); }

    partial void OnDatabaseChanged(string? value)
    {
        if (value != null) _ = LoadSchemasAsync();
        Changed?.Invoke();
    }

    partial void OnSchemaChanged(string? value)
    {
        if (value != null && _withTables) _ = LoadTablesAsync();
        Changed?.Invoke();
    }

    partial void OnTableChanged(string? value) => Changed?.Invoke();

    private async Task LoadDatabasesAsync()
    {
        var p = Profile!;
        Status = "Connecting…";
        try
        {
            Server = await AppServices.Servers.OpenAsync(p);
            if (Server == null) { Status = "Not connected"; return; }
            var dbs = (await new CatalogService(Server, p.Database).ListDatabasesAsync()).Where(d => d.AllowConnections && !d.IsTemplate).Select(d => d.Name).ToList();
            var want = _pendingDb ?? Database ?? p.Database;
            _pendingDb = null;
            Databases = dbs;
            var next = dbs.Contains(want) ? want : dbs.FirstOrDefault();
            if (next == Database) _ = LoadSchemasAsync(); // same name on another server: the setter is a no-op, reload anyway
            else Database = next;
            Status = null;
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task LoadSchemasAsync()
    {
        if (Server == null || Database == null) return;
        try
        {
            var list = (await new CatalogService(Server, Database).ListSchemasAsync(false)).Select(s => s.Name).ToList();
            if (_allowAllSchemas) list.Insert(0, AllSchemas);
            var want = _pendingSchema ?? Schema ?? (list.Contains("public") ? "public" : list.FirstOrDefault());
            _pendingSchema = null;
            Schemas = list;
            var next = list.Contains(want ?? "") ? want : list.FirstOrDefault();
            if (next == Schema) { if (_withTables) _ = LoadTablesAsync(); }
            else Schema = next;
        }
        catch (Exception ex) { Status = ex.Message; }
    }

    private async Task LoadTablesAsync()
    {
        if (Server == null || Database == null || Schema == null || Schema == AllSchemas) return;
        try
        {
            var list = (await new CatalogService(Server, Database).ListRelationsAsync(Schema)).Where(r => r.IsTableLike || r.Kind is ObjectKind.View or ObjectKind.MaterializedView).Select(r => r.Name).ToList();
            var want = _pendingTable ?? Table;
            _pendingTable = null;
            Tables = list;
            Table = want != null && list.Contains(want) ? want : list.FirstOrDefault();
        }
        catch (Exception ex) { Status = ex.Message; }
    }
}

public sealed class EndpointPicker : UserControl
{
    public EndpointPicker(EndpointVm vm)
    {
        DataContext = vm;
        var profile = new ComboBox { ItemsSource = vm.Profiles, MinWidth = 160, [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(EndpointVm.Profile)) };
        profile.ItemTemplate = new FuncDataTemplate<ConnectionProfile>((p, _) => new TextBlock { Text = p?.Name });
        var db = new ComboBox { MinWidth = 130, [!ItemsControl.ItemsSourceProperty] = new Binding(nameof(EndpointVm.Databases)), [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(EndpointVm.Database)) };
        var schema = new ComboBox { MinWidth = 120, [!ItemsControl.ItemsSourceProperty] = new Binding(nameof(EndpointVm.Schemas)), [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(EndpointVm.Schema)) };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        row.Children.Add(new TextBlock { Text = vm.Caption, Classes = { "section" }, Width = 64, VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(profile);
        row.Children.Add(db);
        row.Children.Add(schema);
        if (vm.WithTables)
            row.Children.Add(new ComboBox { MinWidth = 160, [!ItemsControl.ItemsSourceProperty] = new Binding(nameof(EndpointVm.Tables)), [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(EndpointVm.Table)) });
        row.Children.Add(new TextBlock { Classes = { "faint" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.TextProperty] = new Binding(nameof(EndpointVm.Status)) });
        Content = row;
        Margin = new Thickness(0, 2);
    }
}
