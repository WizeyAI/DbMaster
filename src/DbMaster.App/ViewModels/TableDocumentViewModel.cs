using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Editing;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using DbMaster.Core.Storage;
using Material.Icons;

namespace DbMaster.App.ViewModels;

public sealed record FkLink(string[] Columns, string RefTable, string[] RefColumns, string Name);

public partial class TableDocumentViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public DbObject Object { get; private set; }
    protected QuerySession? Session;
    private CancellationTokenSource? _cts;
    protected List<ColumnInfo> ColumnInfos = new();
    protected List<FkLink> ForeignKeys = new();
    protected List<ConstraintInfo> ReferencedBy = new();

    [ObservableProperty] private int _selectedTab;
    [ObservableProperty] private string _whereText = "";
    [ObservableProperty] private string _orderText = "";
    [ObservableProperty] private int _pageSize = AppServices.Settings.TablePageSize;
    [ObservableProperty] private int _page;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private string _rangeText = "";
    [ObservableProperty] private string _countText = "";
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private string _lastSql = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private IGridSource? _dataSource;
    [ObservableProperty] private string _ddl = "";
    [ObservableProperty] private bool _structureLoaded;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private string? _readOnlyReason;
    [ObservableProperty] private int _pendingChanges;
    public bool HasChanges => PendingChanges > 0;
    partial void OnPendingChangesChanged(int value) { OnPropertyChanged(nameof(HasChanges)); IsDirty = value > 0; }
    protected RowIdentity? Identity;
    public EditableGridSource? Editable => DataSource as EditableGridSource;

    public ObservableCollection<InfoTable> StructureTables { get; } = new();
    [ObservableProperty] private InfoTable? _selectedStructure;
    public ObservableCollection<InfoTable> MoreTables { get; } = new();
    [ObservableProperty] private InfoTable? _selectedMore;

    public override IBrush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;
    public bool IsView => Object.Kind is ObjectKind.View or ObjectKind.MaterializedView;
    public bool HasData => Object.IsRelation;
    public override string? StatusText => $"{Target.Profile.Name} · {Target.Database} · {Object.QualifiedName}";
    public string KindLabel => Object.Kind switch
    {
        ObjectKind.PartitionedTable => "partitioned table", ObjectKind.MaterializedView => "materialized view", ObjectKind.ForeignTable => "foreign table",
        _ => Object.Kind.ToString().ToLowerInvariant(),
    };

    private readonly List<(string col, bool desc)> _order = new();

    public TableDocumentViewModel(DbTarget target, DbObject obj, string? where = null)
    {
        Target = target;
        Object = obj;
        Title = obj.Name;
        Subtitle = $"{target.Profile.Name} · {target.Database} · {obj.Schema}";
        Icon = Icons.For(obj.Kind);
        if (where != null) WhereText = where;
    }

    public virtual async Task InitializeAsync()
    {
        Session = new QuerySession(Target.Server, Target.Database);
        var cat = new CatalogService(Target.Server, Target.Database);
        try
        {
            var colsTask = cat.ListColumnsAsync(Object.Oid);
            var consTask = Object.IsTableLike ? cat.ListConstraintsAsync(Object.Oid) : Task.FromResult(new List<ConstraintInfo>());
            var refTask = Object.IsTableLike ? cat.ListReferencingForeignKeysAsync(Object.Oid) : Task.FromResult(new List<ConstraintInfo>());
            await Task.WhenAll(colsTask, consTask, refTask);
            ColumnInfos = colsTask.Result;
            ReferencedBy = refTask.Result;
            ForeignKeys = consTask.Result.Where(k => k.Type == 'f' && k.RefTable != null)
                .Select(k => new FkLink(k.Columns.Split(", "), k.RefTable!, (k.RefColumns ?? "").Split(", "), k.Name)).ToList();
        }
        catch (Exception ex) { Error = ex.Message; }
        await DetectEditabilityAsync(cat);
        if (HasData) await LoadAsync();
        else SelectedTab = 2;
    }

    // ------------------------------------------------------------------ data

    protected virtual string SelectList => Identity?.UseCtid == true ? "ctid::text AS __dbm_ctid, *" : "*";

    private async Task DetectEditabilityAsync(CatalogService cat)
    {
        if (Object.Kind is not (ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.ForeignTable))
        {
            ReadOnlyReason = Object.Kind is ObjectKind.View or ObjectKind.MaterializedView ? "Views are read-only here; edit the base tables or use SQL." : "Read-only";
            return;
        }
        if (Target.Profile.ReadOnly) { ReadOnlyReason = "Connection is read-only"; return; }
        try
        {
            var key = await cat.FindRowKeyAsync(Object.Oid);
            if (key.Count > 0) Identity = new RowIdentity(key, false);
            else if (Object.Kind == ObjectKind.Table) Identity = RowIdentity.Ctid;
            else { ReadOnlyReason = "No primary or unique key: rows cannot be identified safely."; return; }
            CanEdit = true;
            ReadOnlyReason = Identity.UseCtid ? "No primary key: rows are identified by ctid (physical location)." : null;
        }
        catch (Exception ex) { ReadOnlyReason = ex.Message; }
    }

    public string BuildSql(bool forCount = false)
    {
        var sb = new StringBuilder();
        sb.Append(forCount ? "SELECT count(*) FROM " : $"SELECT {SelectList} FROM ").Append(Object.QualifiedName);
        if (!string.IsNullOrWhiteSpace(WhereText)) sb.Append("\nWHERE ").Append(WhereText.Trim());
        if (forCount) return sb.ToString();
        if (_order.Count > 0) sb.Append("\nORDER BY ").Append(string.Join(", ", _order.Select(o => Ident.Quote(o.col) + (o.desc ? " DESC" : ""))));
        else if (!string.IsNullOrWhiteSpace(OrderText)) sb.Append("\nORDER BY ").Append(OrderText.Trim());
        sb.Append($"\nLIMIT {PageSize + 1}");
        if (Page > 0) sb.Append($" OFFSET {(long)Page * PageSize}");
        return sb.ToString();
    }

    [RelayCommand]
    public async Task LoadAsync()
    {
        if (Session == null || !HasData) return;
        if (!await BeforeReloadAsync()) return;
        _cts?.Cancel();
        var cts = _cts = new CancellationTokenSource();
        var ct = cts.Token;
        IsLoading = true;
        IsBusy = true;
        Error = null;
        var sql = BuildSql();
        LastSql = sql;
        var sink = new CollectingSink();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var summary = await Task.Run(() => Session.ExecuteAsync(sql, sink, new ExecOptions { MaxRows = PageSize + 1 }, ct), ct);
            if (ct.IsCancellationRequested) return;
            var err = sink.Messages.FirstOrDefault(m => m.Level == MessageLevel.Error);
            if (err != null) { Error = err.Text + (err.Hint != null ? "\n" + err.Hint : ""); StatusMessage = "Query failed"; return; }
            var result = sink.Results.FirstOrDefault();
            if (result == null) return;
            HasMore = result.Rows.Count > PageSize;
            if (HasMore) result.Rows.RemoveAt(result.Rows.Count - 1);
            ApplyResult(result);
            long first = (long)Page * PageSize;
            RangeText = result.Rows.Count == 0 ? "No rows" : $"Rows {first + 1:N0}–{first + result.Rows.Count:N0}";
            StatusMessage = $"{result.Rows.Count:N0} rows in {QuerySession.Fmt(sw.Elapsed)}";
            if (string.IsNullOrEmpty(CountText)) UpdateEstimate();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Error = ex.Message; }
        finally
        {
            // a superseded load must not clear the spinner of the one that replaced it
            if (ReferenceEquals(_cts, cts)) { IsLoading = false; IsBusy = false; }
        }
    }

    protected virtual async Task<bool> BeforeReloadAsync()
    {
        if (!HasChanges) return true;
        return await Dialogs.ConfirmAsync("Unsaved changes", $"Discard {PendingChanges} pending change(s) and reload?", "Discard and reload", danger: true);
    }

    protected virtual void ApplyResult(QueryResult result)
    {
        var cols = result.Columns.Select(GridColumn.From).ToList();
        MarkKeyColumns(cols);
        if (CanEdit)
        {
            foreach (var c in cols)
            {
                var info = ColumnInfos.FirstOrDefault(x => x.Name == c.Name);
                c.IsReadOnly = info == null || info.Generated != "";
            }
            var src = new EditableGridSource(cols, result.Rows, Identity!.UseCtid ? 1 : 0);
            src.ChangesChanged += (_, _) => PendingChanges = src.ChangeCount;
            DataSource = src;
            PendingChanges = 0;
        }
        else DataSource = new ListGridSource(cols, result.Rows);
    }

    // ------------------------------------------------------------------ editing

    public int AddRow(int after, bool duplicate = false)
    {
        if (Editable is not { } src) return -1;
        var copy = duplicate && after >= 0 && after < src.RowCount ? (string?[])src.GetRowValues(after).Clone() : null;
        if (copy != null)
        {
            // keys and identity/serial defaults must not be copied
            for (int i = 0; i < src.AllColumnNames.Count; i++)
            {
                var info = ColumnInfos.FirstOrDefault(x => x.Name == src.AllColumnNames[i]);
                if (info == null || info.IsPrimaryKey || info.Identity != "" || info.Generated != "" || (info.Default?.StartsWith("nextval(") ?? false)) copy[i] = ChangeSet.Default;
            }
        }
        return src.AddRow(after + 1, copy);
    }

    public void DeleteRows(IEnumerable<int> rows) => Editable?.DeleteRows(rows);

    public void SetCells(IEnumerable<(int row, int col)> cells, string? value)
    {
        if (Editable is not { } src) return;
        foreach (var (r, c) in cells)
        {
            if (value == ChangeSet.Default && src.GetRowState(r) != CellState.Inserted) continue; // DEFAULT only makes sense for new rows
            src.SetCell(r, c, value);
        }
    }

    public void RevertRow(int row) => Editable?.RevertRow(row);

    private (List<RowChange> changes, List<string> sql)? BuildChangeSql()
    {
        if (Editable is not { } src || Identity == null) return null;
        var editCols = ColumnInfos.Select(c => new EditColumn(c.Name, c.DataType, c.Generated != "", c.Identity == "a")).ToList();
        var changes = src.BuildChanges(Identity, name => editCols.Any(c => c.Name == name && !c.IsGenerated));
        var sql = ChangeSet.BuildStatements(Object.QualifiedName, editCols, Identity, changes);
        return (changes, sql);
    }

    [RelayCommand]
    public async Task PreviewChangesAsync()
    {
        var built = BuildChangeSql();
        if (built == null || built.Value.sql.Count == 0) return;
        var edited = await Dialogs.SqlPreviewAsync("Pending changes", ChangeSet.Preview(built.Value.sql), "Open in editor");
        if (edited != null) Main.OpenQuery(Target.Profile, Target.Database, edited);
    }

    [RelayCommand]
    public async Task SaveChangesAsync()
    {
        var built = BuildChangeSql();
        if (built == null) return;
        var (changes, sql) = built.Value;
        if (sql.Count == 0) { Editable?.DiscardChanges(); return; }
        if (Target.Profile.IsProduction || (AppServices.Settings.ConfirmDestructive && changes.Any(c => c.Kind == ChangeKind.Delete)))
        {
            if (await Dialogs.SqlPreviewAsync("Save changes", ChangeSet.Preview(sql), "Save", danger: true,
                    note: Target.Profile.IsProduction ? "This is a PRODUCTION connection. Review the statements below." : "This change set deletes rows.") == null) return;
        }
        IsBusy = true;
        StatusMessage = "Saving…";
        try
        {
            // off the UI thread: opening a fresh pooled connection (TLS, password hashing) must not freeze the window
            var r = await Task.Run(async () =>
            {
                await using var conn = await Target.Server.OpenConnectionAsync(Target.Database);
                return await ChangeSet.ApplyAsync(conn, sql);
            });
            if (!r.Success)
            {
                Error = $"Nothing was saved. Statement {r.Statement + 1} failed:\n{r.Error}";
                StatusMessage = "Save failed";
                return;
            }
            var applied = changes.Where(c => c.Kind != ChangeKind.Update || c.Values.Count > 0).ToList();
            Editable!.AcceptChanges(applied, r.Returned, r.ReturnedColumns);
            Error = null;
            StatusMessage = $"Saved {sql.Count} change(s)";
            Dialogs.Notify($"Saved {sql.Count} change(s) to {Object.Name}", NotifyLevel.Success);
            AppServices.History.Add(new HistoryEntry { ConnectionId = Target.Profile.Id, ConnectionName = Target.Profile.Name, Database = Target.Database, Sql = ChangeSet.Preview(sql), Rows = sql.Count });
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    [RelayCommand]
    public void DiscardChanges() => Editable?.DiscardChanges();

    public override async Task<bool> CanCloseAsync()
    {
        if (!HasChanges) return true;
        return await Dialogs.ConfirmAsync("Unsaved changes", $"{Object.Name} has {PendingChanges} unsaved change(s). Close and discard them?", "Discard", danger: true);
    }

    protected void MarkKeyColumns(List<GridColumn> cols)
    {
        foreach (var c in cols)
        {
            var info = ColumnInfos.FirstOrDefault(x => x.Name == c.Name);
            if (info != null) { c.IsKey = info.IsPrimaryKey; c.IsForeignKey = info.IsForeignKey; }
            var o = _order.FindIndex(x => x.col == c.Name);
            if (o >= 0) c.Sort = _order[o].desc ? -1 : 1;
        }
    }

    private void UpdateEstimate()
    {
        if (Object.EstimatedRows is double est && est >= 0 && string.IsNullOrWhiteSpace(WhereText))
            CountText = $"≈ {est:N0} rows";
        else if (!HasMore && Page == 0 && DataSource != null)
            CountText = $"{DataSource.RowCount:N0} rows";
        else CountText = "";
    }

    [RelayCommand]
    private async Task CountAsync()
    {
        CountText = "Counting…";
        try
        {
            var n = await new CatalogService(Target.Server, Target.Database).ExactCountAsync(Object.QualifiedName, string.IsNullOrWhiteSpace(WhereText) ? null : WhereText);
            CountText = $"{n:N0} rows";
        }
        catch (Exception ex) { CountText = ""; Error = ex.Message; }
    }

    [RelayCommand] private async Task ApplyFilterAsync() { Page = 0; CountText = ""; await LoadAsync(); }
    [RelayCommand] private async Task ClearFilterAsync() { WhereText = ""; _order.Clear(); OrderText = ""; Page = 0; CountText = ""; await LoadAsync(); }
    [RelayCommand] private async Task NextPageAsync() { if (!HasMore) return; Page++; await LoadAsync(); }
    [RelayCommand] private async Task PrevPageAsync() { if (Page == 0) return; Page--; await LoadAsync(); }
    [RelayCommand] private async Task FirstPageAsync() { if (Page == 0) return; Page = 0; await LoadAsync(); }
    [RelayCommand] private void Cancel() { _cts?.Cancel(); IsLoading = false; StatusMessage = "Cancelled"; }

    public async Task SortByAsync(string column, bool add)
    {
        int i = _order.FindIndex(o => o.col == column);
        if (!add)
        {
            var current = i >= 0 ? _order[i] : default;
            _order.Clear();
            if (i < 0) _order.Add((column, false));
            else if (!current.desc) _order.Add((column, true));
        }
        else
        {
            if (i < 0) _order.Add((column, false));
            else if (!_order[i].desc) _order[i] = (column, true);
            else _order.RemoveAt(i);
        }
        OrderText = string.Join(", ", _order.Select(o => Ident.Quote(o.col) + (o.desc ? " DESC" : "")));
        Page = 0;
        await LoadAsync();
    }

    public async Task FilterByCellAsync(string column, string? value, string op)
    {
        var col = Ident.Quote(column);
        var info = ColumnInfos.FirstOrDefault(c => c.Name == column);
        string lit = value == null ? "NULL" : Ident.Literal(value) + (info != null && info.DataType != "text" ? "::" + info.DataType : "");
        var cond = op switch
        {
            "null" => $"{col} IS NULL",
            "notnull" => $"{col} IS NOT NULL",
            "ne" => value == null ? $"{col} IS NOT NULL" : $"{col} <> {lit}",
            "like" => $"{col}::text ILIKE {Ident.Literal("%" + ExportHelper.EscapeLike(value ?? "") + "%")}",
            "gt" => $"{col} > {lit}",
            "lt" => $"{col} < {lit}",
            _ => value == null ? $"{col} IS NULL" : $"{col} = {lit}",
        };
        WhereText = string.IsNullOrWhiteSpace(WhereText) ? cond : $"({WhereText.Trim()}) AND {cond}";
        Page = 0;
        CountText = "";
        await LoadAsync();
    }

    public IEnumerable<FkLink> ForeignKeysFor(string column) => ForeignKeys.Where(f => f.Columns.Contains(column));
    public IEnumerable<ConstraintInfo> ReferencesTo(string column) => ReferencedBy.Where(r => (r.RefColumns ?? "").Split(", ").Contains(column));

    public async Task OpenReferencedAsync(FkLink fk, Func<string, string?> valueOf)
    {
        var parts = fk.RefTable.Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('"') : "public";
        var name = parts.Length == 2 ? parts[1].Trim('"') : parts[0].Trim('"');
        var cat = new CatalogService(Target.Server, Target.Database);
        var rel = await cat.ResolveRelationAsync(schema, name);
        if (rel == null) return;
        var where = string.Join(" AND ", fk.Columns.Zip(fk.RefColumns, (c, rc) => valueOf(c) is { } v ? $"{Ident.Quote(rc)} = {Ident.Literal(v)}" : $"{Ident.Quote(rc)} IS NULL"));
        await Main.OpenTableAsync(Target, rel, where);
    }

    public async Task OpenReferencingAsync(ConstraintInfo fk, Func<string, string?> valueOf)
    {
        var parts = (fk.RefTable ?? "").Split('.', 2);
        var schema = parts.Length == 2 ? parts[0].Trim('"') : "public";
        var name = parts.Length == 2 ? parts[1].Trim('"') : parts[0].Trim('"');
        var rel = await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(schema, name);
        if (rel == null) return;
        var fromCols = fk.Columns.Split(", ");
        var toCols = (fk.RefColumns ?? "").Split(", ");
        var where = string.Join(" AND ", fromCols.Zip(toCols, (fc, tc) => valueOf(tc) is { } v ? $"{Ident.Quote(fc)} = {Ident.Literal(v)}" : $"{Ident.Quote(fc)} IS NULL"));
        await Main.OpenTableAsync(Target, rel, where);
    }

    [RelayCommand]
    private void OpenSqlInEditor() => Main.OpenQuery(Target.Profile, Target.Database, LastSql + ";");

    [RelayCommand]
    private async Task ExportPageAsync(string format) => await ExportHelper.ExportGridAsync(DataSource, format, Object.Name);

    // ------------------------------------------------------------------ structure & more

    partial void OnSelectedTabChanged(int value)
    {
        if (value >= 1 && !StructureLoaded) _ = LoadStructureAsync();
    }

    /// <summary>Opens the table designer for this table. Set by the forms module.</summary>
    public static Func<MainViewModel, DbTarget, DbObject, Task>? DesignHandler { get; set; }

    [RelayCommand]
    private Task EditStructureAsync() => DesignHandler?.Invoke(Main, Target, Object) ?? Task.CompletedTask;

    [RelayCommand]
    private async Task EditPropertiesAsync()
    {
        if (ObjectDocumentViewModel.EditHandler is not { } edit) return;
        var updated = await edit(Main, Target, Object);
        if (updated == null) return;
        if (updated.Name == Object.Name && updated.Schema == Object.Schema) { await LoadStructureAsync(); return; }
        var main = Main;
        await main.CloseDocumentAsync(this);
        if (await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(updated.Schema, updated.Name) is { } moved)
            await main.OpenTableAsync(Target, moved);
    }

    [RelayCommand]
    public async Task LoadStructureAsync()
    {
        StructureLoaded = true;
        var cat = new CatalogService(Target.Server, Target.Database);
        var gen = new DdlGenerator(cat);
        try
        {
            var o = Object;
            var cols = cat.ListColumnsAsync(o.Oid);
            var idx = cat.ListIndexesAsync(o.Oid);
            var cons = o.IsTableLike ? cat.ListConstraintsAsync(o.Oid) : Task.FromResult(new List<ConstraintInfo>());
            var refs = o.IsTableLike ? cat.ListReferencingForeignKeysAsync(o.Oid) : Task.FromResult(new List<ConstraintInfo>());
            var trg = cat.ListTriggersAsync(o.Oid);
            var pol = o.IsTableLike ? cat.ListPoliciesAsync(o.Oid) : Task.FromResult(new List<PolicyInfo>());
            var parts = o.Kind == ObjectKind.PartitionedTable ? cat.ListPartitionTreeAsync(o.Oid) : Task.FromResult(new List<PartitionInfo>());
            var deps = cat.ListDependenciesAsync(1259, o.Oid);
            var privs = cat.ListTablePrivilegesAsync(o.Oid);
            var stats = cat.GetTableStatsAsync(o.Oid);
            var ddl = gen.GenerateAsync(o);
            await Task.WhenAll(cols, idx, cons, refs, trg, pol, parts, deps, privs, stats, ddl);

            StructureTables.Clear();
            StructureTables.Add(new InfoTable("Columns", new[] { "#", "Name", "Type", "Nullable", "Default", "Identity / generated", "Collation", "Key", "Comment" },
                cols.Result.Select(c => new string?[]
                {
                    c.Attnum.ToString(), c.Name, c.DataType, c.NotNull ? "NOT NULL" : "null", c.Default,
                    c.Identity switch { "a" => "ALWAYS AS IDENTITY", "d" => "BY DEFAULT AS IDENTITY", _ => c.Generated is "s" or "v" ? "GENERATED " + (c.Generated == "s" ? "STORED" : "VIRTUAL") : null },
                    c.Collation, c.IsPrimaryKey ? "PK" : c.IsForeignKey ? "FK" : null, c.Comment,
                }), "#"));
            StructureTables.Add(new InfoTable("Indexes", new[] { "Name", "Columns", "Method", "Unique", "Primary", "Valid", "Size", "Scans", "Definition" },
                idx.Result.Select(i => new string?[] { i.Name, i.Columns, i.Method, i.IsUnique ? "yes" : "", i.IsPrimary ? "yes" : "", i.IsValid ? "yes" : "INVALID", FormatBytes(i.SizeBytes), i.Scans.ToString(), i.Definition }), "Scans"));
            if (o.IsTableLike)
            {
                StructureTables.Add(new InfoTable("Constraints", new[] { "Name", "Type", "Columns", "References", "Definition", "Validated", "Deferrable" },
                    cons.Result.Select(k => new string?[] { k.Name, k.TypeName, k.Columns, k.RefTable == null ? null : $"{k.RefTable} ({k.RefColumns})", k.Definition, k.Validated ? "yes" : "NOT VALID", k.Deferrable ? "yes" : "" })));
                StructureTables.Add(new InfoTable("Referenced by", new[] { "Constraint", "Table", "Columns", "Our columns", "Definition" },
                    refs.Result.Select(k => new string?[] { k.Name, k.RefTable, k.Columns, k.RefColumns, k.Definition })));
            }
            StructureTables.Add(new InfoTable("Triggers", new[] { "Name", "Timing", "Events", "Function", "Enabled", "Definition" },
                trg.Result.Select(t => new string?[] { t.Name, t.Timing, t.Events, t.Function, t.Enabled ? "yes" : "disabled", t.Definition })));
            if (o.IsTableLike)
                StructureTables.Add(new InfoTable("Policies", new[] { "Name", "Command", "Type", "Roles", "Using", "With check" },
                    pol.Result.Select(p => new string?[] { p.Name, p.Command, p.Permissive ? "permissive" : "restrictive", p.Roles, p.Using, p.WithCheck })));
            if (o.Kind == ObjectKind.PartitionedTable)
            {
                // the whole hierarchy: partitions of partitions are indented under their parent
                StructureTables.Insert(0, new InfoTable("Partitions", new[] { "Partition", "Level", "Parent", "Bound", "Sub-partitioned by", "Estimated rows", "Size" },
                    parts.Result.Select(p => new string?[]
                    {
                        new string(' ', (p.Level - 1) * 4) + (p.Level > 1 ? "└ " : "") + (p.Schema == o.Schema ? p.Name : p.Schema + "." + p.Name),
                        p.Level.ToString(), p.Parent, p.Bound, p.PartitionKey, p.EstimatedRows?.ToString("N0"), FormatBytes(p.SizeBytes),
                    })));
            }
            SelectedStructure = StructureTables[0];

            MoreTables.Clear();
            MoreTables.Add(new InfoTable("Statistics", new[] { "Metric", "Value" }, stats.Result.Select(s => new string?[] { s.Key, s.Value })));
            MoreTables.Add(new InfoTable("Dependencies", new[] { "Direction", "Type", "Object", "Dependency" }, deps.Result.Select(d => new string?[] { d.Direction, d.ObjectType, d.Identity, d.DepType })));
            MoreTables.Add(new InfoTable("Privileges", new[] { "Grantee", "Privilege", "Column", "Grantable", "Grantor" }, privs.Result.Select(p => new string?[] { p.Grantee, p.Privilege, p.Column, p.Grantable ? "yes" : "", p.Grantor })));
            SelectedMore = MoreTables[0];
            Ddl = ddl.Result;
        }
        catch (Exception ex)
        {
            Ddl = "-- " + ex.Message;
            Error = ex.Message;
        }
    }

    public static string FormatBytes(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} kB",
        _ => $"{b} B",
    };

    [RelayCommand]
    private void OpenDdlInEditor() => Main.OpenQuery(Target.Profile, Target.Database, Ddl);

    public override SavedTab? ToSavedTab() => new() { Kind = "table", ConnectionId = Target.Profile.Id, Database = Target.Database, Schema = Object.Schema, ObjectName = Object.Name, Title = Title };

    public override async Task OnClosedAsync()
    {
        _cts?.Cancel();
        if (Session != null) await Session.DisposeAsync();
    }
}

public static class ExportHelper
{
    /// <summary>A value used as a LIKE pattern must not act as one: %, _ and the escape character are escaped.</summary>
    public static string EscapeLike(string value) => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    public static async Task ExportGridAsync(IGridSource? src, string format, string baseName)
    {
        if (src == null) return;
        var ext = format switch { "json" => "json", "sql" => "sql", "xlsx" => "xlsx", "md" => "md", _ => "csv" };
        var path = await Dialogs.SaveFileAsync("Export", $"{baseName}.{ext}", (ext.ToUpperInvariant(), new[] { "*." + ext }));
        if (path == null) return;
        var cols = src.Columns.Select(c => c.ToFormat()).ToList();
        var rows = Enumerable.Range(0, src.RowCount).Select(r => Enumerable.Range(0, cols.Count).Select(c => src.GetCell(r, c)).ToArray()).ToList();
        try
        {
            await Task.Run(() =>
            {
                if (ext == "xlsx") DbMaster.Core.Transfer.XlsxWriter.Write(path, cols, rows, baseName);
                else
                {
                    var fmt = ext switch { "json" => DbMaster.Core.Transfer.TextFormat.Json, "sql" => DbMaster.Core.Transfer.TextFormat.SqlInsert, "md" => DbMaster.Core.Transfer.TextFormat.Markdown, _ => DbMaster.Core.Transfer.TextFormat.Csv };
                    using var w = new StreamWriter(path, false, new UTF8Encoding(false));
                    DbMaster.Core.Transfer.TextFormats.Write(w, fmt, cols, rows, true, baseName);
                }
            });
            Dialogs.Notify($"Exported {rows.Count:N0} rows to {Path.GetFileName(path)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Export", ex.Message); }
    }
}
