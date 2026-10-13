using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;

namespace DbMaster.Wpf.Forms;

/// <summary>Grid source over the designer's column list. Boolean columns accept true/false/yes/no/1/0/x.</summary>
public sealed class DesignerGridSource : IGridSource
{
    public sealed class Col
    {
        public string Name = "", Type = "text", Default = "", Identity = "", Comment = "";
        public bool NotNull, Pk, Unique;
        public string? OriginalName;
        public string? Collation, Generated;
    }

    public List<Col> Items { get; } = new();
    private static readonly string[] Names = { "Name", "Type", "Not null", "Default", "Primary key", "Unique", "Identity", "Comment" };
    public IReadOnlyList<GridColumn> Columns { get; } = Names.Select((n, i) => new GridColumn
    {
        Name = n, TypeName = i is 2 or 4 or 5 ? "boolean" : "text", TypeOid = i is 2 or 4 or 5 ? 16u : 25u, Width = i switch { 0 => 170, 1 => 170, 3 => 170, 7 => 220, 6 => 110, _ => 90 },
    }).ToList();
    public int RowCount => Items.Count;
    public bool IsReadOnly => false;
    public event EventHandler? DataChanged;
    public event EventHandler? SchemaChanged;
    public event EventHandler? Edited;

    public string? GetCell(int row, int col)
    {
        var c = Items[row];
        return col switch
        {
            0 => c.Name, 1 => c.Type, 2 => c.NotNull ? "t" : "f", 3 => c.Default, 4 => c.Pk ? "t" : "f", 5 => c.Unique ? "t" : "f",
            6 => c.Identity switch { "a" => "ALWAYS", "d" => "BY DEFAULT", _ => "" }, 7 => c.Comment, _ => null,
        };
    }

    public CellState GetRowState(int row) => Items[row].OriginalName == null ? CellState.Inserted : CellState.Normal;

    private static bool Truthy(string? v) => v != null && v.Trim().ToLowerInvariant() is "t" or "true" or "yes" or "y" or "1" or "x" or "✓";

    public bool SetCell(int row, int col, string? value)
    {
        var c = Items[row];
        switch (col)
        {
            case 0: c.Name = value?.Trim() ?? ""; break;
            case 1: c.Type = value?.Trim() ?? "text"; break;
            case 2: c.NotNull = Truthy(value); break;
            case 3: c.Default = value ?? ""; break;
            case 4: c.Pk = Truthy(value); if (c.Pk) c.NotNull = true; break;
            case 5: c.Unique = Truthy(value); break;
            case 6:
                var v = (value ?? "").Trim().ToUpperInvariant();
                c.Identity = v.StartsWith("A") ? "a" : v.StartsWith("B") || v.StartsWith("D") ? "d" : "";
                if (c.Identity != "") { c.NotNull = true; c.Default = ""; }
                break;
            case 7: c.Comment = value ?? ""; break;
        }
        Raise();
        return true;
    }

    public void Toggle(int row, int col)
    {
        if (col is 2 or 4 or 5) SetCell(row, col, GetCell(row, col) == "t" ? "f" : "t");
        else if (col == 6) SetCell(row, col, Items[row].Identity switch { "" => "ALWAYS", "a" => "BY DEFAULT", _ => "" });
    }

    public void Raise()
    {
        DataChanged?.Invoke(this, EventArgs.Empty);
        Edited?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseSchema() => SchemaChanged?.Invoke(this, EventArgs.Empty);
}

public sealed partial class TableDesignerViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public DbObject? Existing { get; private set; }
    private TableDef? _before;
    public DesignerGridSource Columns { get; } = new();
    public ObservableCollection<string> Schemas { get; } = new();
    public List<string> TypeSuggestions { get; private set; } = new();

    [ObservableProperty] private string _tableName = "";
    [ObservableProperty] private string _schema;
    [ObservableProperty] private string _comment = "";
    [ObservableProperty] private string _checks = "";
    [ObservableProperty] private bool _unlogged;
    [ObservableProperty] private string _sql = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isNew;

    public override System.Windows.Media.Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;

    public TableDesignerViewModel(DbTarget target, string schema, DbObject? existing)
    {
        Target = target;
        _schema = schema;
        Existing = existing;
        IsNew = existing == null;
        Icon = IconKind.TableEdit;
        Title = existing == null ? "New table" : "Design " + existing.Name;
        Subtitle = $"{target.Profile.Name} · {target.Database}";
        Columns.Edited += (_, _) => Rebuild();
        Schemas.Add(schema);
    }

    public static async Task OpenAsync(MainViewModel main, DbTarget t, string schema, DbObject? existing)
    {
        var vm = main.Add(new TableDesignerViewModel(t, schema, existing));
        await vm.LoadAsync();
    }

    public async Task LoadAsync()
    {
        var cat = new CatalogService(Target.Server, Target.Database);
        foreach (var s in await cat.ListSchemasAsync(false)) if (!Schemas.Contains(s.Name)) Schemas.Add(s.Name);
        OnPropertyChanged(nameof(Schema));
        try
        {
            var cache = await AppServices.Caches.GetAsync(Target.Server, Target.Database);
            TypeSuggestions = new[] { "bigint", "integer", "text", "varchar(255)", "boolean", "numeric(12,2)", "timestamptz", "date", "uuid", "jsonb" }.Concat(cache.Types).Distinct().ToList();
        }
        catch { }
        if (Existing != null)
        {
            _before = await DdlExecutor.LoadTableDefAsync(cat, Existing);
            TableName = _before.Name;
            Comment = _before.Comment ?? "";
            foreach (var c in _before.Columns)
                Columns.Items.Add(new DesignerGridSource.Col
                {
                    Name = c.Name, OriginalName = c.Name, Type = c.Type, NotNull = c.NotNull, Default = c.Default ?? "", Identity = c.Identity,
                    Pk = c.PrimaryKey, Unique = c.Unique, Comment = c.Comment ?? "", Collation = c.Collation, Generated = c.Generated,
                });
        }
        else
        {
            TableName = "new_table";
            Columns.Items.Add(new DesignerGridSource.Col { Name = "id", Type = "bigint", Identity = "a", Pk = true, NotNull = true });
            Columns.Items.Add(new DesignerGridSource.Col { Name = "name", Type = "text", NotNull = true });
            Columns.Items.Add(new DesignerGridSource.Col { Name = "created_at", Type = "timestamptz", NotNull = true, Default = "now()" });
        }
        Columns.RaiseSchema();
        Columns.Raise();
    }

    partial void OnTableNameChanged(string value) => Rebuild();
    partial void OnSchemaChanged(string value) => Rebuild();
    partial void OnCommentChanged(string value) => Rebuild();
    partial void OnChecksChanged(string value) => Rebuild();
    partial void OnUnloggedChanged(bool value) => Rebuild();

    private TableDef Current() => new()
    {
        Schema = Schema, Name = TableName.Trim(), Comment = string.IsNullOrWhiteSpace(Comment) ? null : Comment, Unlogged = Unlogged,
        PrimaryKeyName = _before?.PrimaryKeyName,
        Checks = Checks.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList(),
        Columns = Columns.Items.Where(c => c.Name.Length > 0).Select(c => new ColumnDef
        {
            Name = c.Name, OriginalName = c.OriginalName, Type = c.Type, NotNull = c.NotNull || c.Pk, Default = string.IsNullOrWhiteSpace(c.Default) ? null : c.Default,
            Identity = c.Identity, PrimaryKey = c.Pk, Unique = c.Unique, Comment = string.IsNullOrWhiteSpace(c.Comment) ? null : c.Comment, Collation = c.Collation, Generated = c.Generated,
        }).ToList(),
    };

    private void Rebuild()
    {
        try
        {
            var cur = Current();
            if (_before == null) Sql = DdlBuilder.CreateTable(cur);
            else
            {
                var alters = DdlBuilder.AlterTable(_before, cur);
                if (cur.Checks.Count > 0) alters.AddRange(cur.Checks.Select(ch => $"ALTER TABLE {DbMaster.Core.Sql.Ident.Qualified(cur.Schema, cur.Name)} ADD CHECK ({ch})"));
                Sql = alters.Count == 0 ? "-- No changes" : string.Join(";\n", alters) + ";";
            }
            IsDirty = _before == null || !Sql.StartsWith("-- No changes");
        }
        catch (Exception ex) { Sql = "-- " + ex.Message; }
    }

    [RelayCommand]
    private void AddColumn()
    {
        Columns.Items.Add(new DesignerGridSource.Col { Name = $"column{Columns.Items.Count + 1}", Type = "text" });
        Columns.Raise();
    }

    public void RemoveColumns(IEnumerable<int> rows)
    {
        foreach (var r in rows.OrderByDescending(x => x)) if (r >= 0 && r < Columns.Items.Count) Columns.Items.RemoveAt(r);
        Columns.Raise();
    }

    /// <summary>Swaps two columns; false when nothing moved (bounds, or an existing table whose columns cannot be reordered).</summary>
    public bool Move(int row, int delta)
    {
        int to = row + delta;
        if (row < 0 || to < 0 || to >= Columns.Items.Count) return false;
        if (Existing != null) { Dialogs.Notify("PostgreSQL cannot reorder existing columns.", NotifyLevel.Warning); return false; }
        (Columns.Items[row], Columns.Items[to]) = (Columns.Items[to], Columns.Items[row]);
        Columns.Raise();
        return true;
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (string.IsNullOrWhiteSpace(TableName)) { Error = "Enter a table name."; return; }
        if (Sql.StartsWith("-- No changes")) return;
        var drops = Sql.Split('\n').Count(l => l.Contains(" DROP COLUMN "));
        if (drops > 0 && !await Dialogs.ConfirmAsync("Drop columns", $"{drops} column(s) will be dropped with their data. Continue?", "Apply", danger: true)) return;
        IsBusy = true;
        Error = null;
        var sql = Sql;
        DdlResult r;
        // off the UI thread (connecting can block); a lost connection shows as an error instead of leaving the tab busy
        try { r = await Task.Run(() => DdlExecutor.ExecuteAsync(Target.Server, Target.Database, sql)); }
        catch (Exception ex) { IsBusy = false; Error = ex.Message; return; }
        IsBusy = false;
        if (!r.Success) { Error = r.Error; return; }
        AppServices.Caches.Invalidate(Target.Server, Target.Database);
        Dialogs.Notify(_before == null ? $"Created {Schema}.{TableName}" : $"Altered {Schema}.{TableName}", NotifyLevel.Success);
        await Main.Explorer.RefreshSchemaAsync(Target.Profile.Id, Target.Database, Schema);
        var rel = await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(Schema, TableName.Trim());
        IsDirty = false;
        await Main.CloseDocumentAsync(this);
        if (rel != null) await Main.OpenTableAsync(Target, rel);
    }

    [RelayCommand]
    private void OpenSqlInEditor() => Main.OpenQuery(Target.Profile, Target.Database, Sql);
}
