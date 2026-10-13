using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Editing;
using DbMaster.Core.Query;
using DbMaster.Core.Transfer;

namespace DbMaster.Wpf.ViewModels;

public sealed partial class ResultTabViewModel : ObservableObject
{
    public QueryResult Result { get; }
    public ListGridSource Source { get; }
    [ObservableProperty] private string _title;
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private string _quickFilter = "";
    [ObservableProperty] private bool _isComplete;

    public ResultTabViewModel(QueryResult result, int number)
    {
        Result = result;
        _title = $"Result {number}";
        Source = new ListGridSource(result.Columns.Select(GridColumn.From).ToList(), new List<string?[]>());
        _gridSource = Source;
    }

    public string Statement => Result.Statement;

    // ------------------------------------------------------------------ editable results (single table with a key)

    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private bool _isEditing;
    [ObservableProperty] private int _pendingChanges;
    [ObservableProperty] private string? _editError;
    [ObservableProperty] private IGridSource? _gridSource;
    private DbTarget? _target;
    private DbObject? _table;
    private RowIdentity? _identity;
    private List<ColumnInfo> _tableCols = new();
    private List<string> _realNames = new();
    public string EditHint => _table == null ? "" : $"Editing {_table.QualifiedName}";

    partial void OnIsEditingChanged(bool value)
    {
        if (value && _table != null)
        {
            var cols = _realNames.Select((n, i) =>
            {
                var info = _tableCols.First(c => c.Name == n);
                return new GridColumn { Name = n, TypeName = info.DataType, TypeOid = info.TypeOid, IsKey = info.IsPrimaryKey, IsReadOnly = info.Generated != "" };
            }).ToList();
            // all rows, not the filtered view: RowAt() goes through the filter and leaving edit mode writes every row back
            var rows = Source.AllRows.Select(r => (string?[])r.Clone()).ToList();
            var src = new EditableGridSource(cols, rows, 0);
            src.ChangesChanged += (_, _) => PendingChanges = src.ChangeCount;
            GridSource = src;
        }
        else
        {
            GridSource = Source;
            PendingChanges = 0;
        }
    }

    public async Task DetectEditableAsync(DbTarget target)
    {
        try
        {
            var oids = Result.Columns.Select(c => c.TableOid).Distinct().ToList();
            if (oids.Count != 1 || oids[0] == 0 || Result.Columns.Any(c => c.ColumnAttnum is null or <= 0)) return;
            if (Result.Columns.Select(c => c.ColumnAttnum).Distinct().Count() != Result.Columns.Count) return;
            var cat = new CatalogService(target.Server, target.Database);
            var rel = await cat.ResolveRelationAsync(oids[0]);
            if (rel == null || rel.Kind is not (ObjectKind.Table or ObjectKind.PartitionedTable)) return;
            var cols = await cat.ListColumnsAsync(rel.Oid);
            var names = Result.Columns.Select(c => cols.FirstOrDefault(x => x.Attnum == c.ColumnAttnum)?.Name).ToList();
            if (names.Any(n => n == null)) return;
            var key = await cat.FindRowKeyAsync(rel.Oid);
            if (key.Count == 0 || !key.All(names.Contains)) return;
            _target = target;
            _table = rel;
            _tableCols = cols;
            _realNames = names!;
            _identity = new RowIdentity(key, false);
            CanEdit = !target.Profile.ReadOnly;
            OnPropertyChanged(nameof(EditHint));
        }
        catch { /* not editable */ }
    }

    [RelayCommand]
    private async Task SaveEditsAsync()
    {
        if (GridSource is not EditableGridSource src || _target == null || _table == null || _identity == null) return;
        var editCols = _tableCols.Select(c => new EditColumn(c.Name, c.DataType, c.Generated != "", c.Identity == "a")).ToList();
        var changes = src.BuildChanges(_identity, n => _realNames.Contains(n));
        var sql = ChangeSet.BuildStatements(_table.QualifiedName, editCols, _identity, changes, returning: false);
        if (sql.Count == 0) return;
        if (_target.Profile.IsProduction && await Dialogs.SqlPreviewAsync("Save changes", ChangeSet.Preview(sql), "Save", danger: true, note: "PRODUCTION connection") == null) return;
        ApplyResult r;
        try
        {
            await using var conn = await _target.Server.OpenConnectionAsync(_target.Database);
            r = await ChangeSet.ApplyAsync(conn, sql);
        }
        catch (Exception ex) { EditError = ex.Message; return; }
        if (!r.Success) { EditError = r.Error; return; }
        EditError = null;
        src.AcceptChanges(changes.Where(c => c.Kind != ChangeKind.Update || c.Values.Count > 0).ToList(), r.Returned, r.ReturnedColumns);
        // write accepted values back to the read-only result so leaving edit mode shows them
        Source.ReplaceRows(Enumerable.Range(0, src.RowCount).Select(i => (string?[])src.GetRowValues(i).Clone()).ToList());
        Dialogs.Notify($"Saved {sql.Count} change(s) to {_table.Name}", NotifyLevel.Success);
    }

    [RelayCommand]
    private async Task PreviewEditsAsync()
    {
        if (GridSource is not EditableGridSource src || _table == null || _identity == null) return;
        var editCols = _tableCols.Select(c => new EditColumn(c.Name, c.DataType, c.Generated != "", c.Identity == "a")).ToList();
        var sql = ChangeSet.BuildStatements(_table.QualifiedName, editCols, _identity, src.BuildChanges(_identity, n => _realNames.Contains(n)), returning: false);
        await Dialogs.SqlPreviewAsync("Pending changes", ChangeSet.Preview(sql), "Close");
    }

    [RelayCommand]
    private void DiscardEdits() => (GridSource as EditableGridSource)?.DiscardChanges();

    public void Append(IReadOnlyList<string?[]> rows)
    {
        Source.Append(rows);
        Summary = $"{Source.TotalRows:N0} rows";
    }

    public void Complete()
    {
        IsComplete = true;
        Summary = $"{Source.TotalRows:N0} rows{(Result.Truncated ? " (limited)" : "")} · {QuerySession.Fmt(Result.Elapsed)}";
    }

    partial void OnQuickFilterChanged(string value)
    {
        Source.QuickFilter = value;
        Summary = string.IsNullOrWhiteSpace(value) ? $"{Source.TotalRows:N0} rows" : $"{Source.RowCount:N0} of {Source.TotalRows:N0} rows";
    }

    public void HeaderClicked(int col)
    {
        var c = Source.Columns[col];
        int dir = c.Sort switch { 0 => 1, 1 => -1, _ => 0 };
        Source.SortBy(col, dir);
    }

    [RelayCommand]
    private async Task ExportAsync(string format)
    {
        var (fmt, ext, name) = format switch
        {
            "json" => (TextFormat.Json, "json", "JSON"),
            "sql" => (TextFormat.SqlInsert, "sql", "SQL"),
            "md" => (TextFormat.Markdown, "md", "Markdown"),
            "html" => (TextFormat.Html, "html", "HTML"),
            "xml" => (TextFormat.Xml, "xml", "XML"),
            "tsv" => (TextFormat.Tsv, "tsv", "TSV"),
            "xlsx" => (TextFormat.Csv, "xlsx", "Excel"),
            _ => (TextFormat.Csv, "csv", "CSV"),
        };
        var path = await Dialogs.SaveFileAsync("Export result", $"result.{ext}", (name, new[] { "*." + ext }));
        if (path == null) return;
        var cols = Source.Columns.Select(c => c.ToFormat()).ToList();
        var rows = Enumerable.Range(0, Source.RowCount).Select(Source.RowAt);
        await Task.Run(() =>
        {
            if (ext == "xlsx") XlsxWriter.Write(path, cols, rows, "Result");
            else
            {
                using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
                TextFormats.Write(w, fmt, cols, rows, true, "result");
            }
        });
        Dialogs.Notify($"Exported {Source.RowCount:N0} rows to {Path.GetFileName(path)}", NotifyLevel.Success);
    }
}
