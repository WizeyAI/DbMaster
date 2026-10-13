using System.Globalization;
using DbMaster.Core.Query;
using DbMaster.Core.Transfer;

namespace DbMaster.Wpf.Controls.Data;

public enum CellState : byte { Normal, Modified, Inserted, Deleted, Error }

public sealed class GridColumn
{
    public string Name { get; init; } = "";
    public string TypeName { get; init; } = "";
    public uint TypeOid { get; init; }
    public bool IsKey { get; set; }
    public bool IsForeignKey { get; set; }
    public bool IsReadOnly { get; set; }
    public double Width { get; set; }
    /// <summary>True once the user dragged the column edge; auto-sizing then leaves it alone.</summary>
    public bool UserSized { get; set; }
    /// <summary>How many rows were sampled when the width was computed (-1 = never).</summary>
    public int SizedSample { get; set; } = -1;
    /// <summary>1 = ascending, -1 = descending, 0 = none.</summary>
    public int Sort { get; set; }
    public object? Tag { get; set; }

    public bool IsNumeric => TypeOid is 20 or 21 or 23 or 26 or 700 or 701 or 1700 or 790 || TypeName is "bigint" or "integer" or "smallint" or "numeric" or "real" or "double precision" or "money" or "oid" || TypeName.StartsWith("numeric(");
    public bool IsBoolean => TypeOid == 16 || TypeName == "boolean";
    public bool IsJson => TypeOid is 114 or 3802 || TypeName is "json" or "jsonb";
    public FormatColumn ToFormat() => new(Name, TypeName, TypeOid);

    public static GridColumn From(ResultColumn c) => new() { Name = c.Name, TypeName = c.TypeName, TypeOid = c.TypeOid };
}

/// <summary>What the grid renders. Implementations must be cheap: the grid calls GetCell for every visible cell on every frame.</summary>
public interface IGridSource
{
    int RowCount { get; }
    IReadOnlyList<GridColumn> Columns { get; }
    string? GetCell(int row, int col);
    CellState GetCellState(int row, int col) => CellState.Normal;
    CellState GetRowState(int row) => CellState.Normal;
    bool IsReadOnly => true;
    /// <summary>Called by the grid when the user commits an in-place edit. Return false to reject.</summary>
    bool SetCell(int row, int col, string? value) => false;
    event EventHandler? DataChanged;
    event EventHandler? SchemaChanged;
}

/// <summary>In-memory rows with client-side sort and quick filter applied through an index map.</summary>
public class ListGridSource : IGridSource
{
    protected readonly List<string?[]> Rows;
    private List<GridColumn> _columns;
    private int[]? _view;
    private string? _filter;
    private int _sortCol = -1;
    private int _sortDir;

    public ListGridSource(List<GridColumn> columns, List<string?[]> rows)
    {
        _columns = columns;
        Rows = rows;
    }

    public IReadOnlyList<GridColumn> Columns => _columns;
    public virtual int RowCount => _view?.Length ?? Rows.Count;
    public int TotalRows => Rows.Count;
    /// <summary>Every row in data order, ignoring the filter and sort of the view.</summary>
    public IReadOnlyList<string?[]> AllRows => Rows;
    public virtual bool IsReadOnly => true;
    public event EventHandler? DataChanged;
    public event EventHandler? SchemaChanged;

    public int DataIndex(int viewRow) => _view != null ? _view[viewRow] : viewRow;
    public string?[] RowAt(int viewRow) => Rows[DataIndex(viewRow)];
    public virtual string? GetCell(int row, int col)
    {
        var r = Rows[DataIndex(row)];
        return col < r.Length ? r[col] : null;
    }

    public void Append(IReadOnlyList<string?[]> rows)
    {
        Rows.AddRange(rows);
        if (_view != null) Rebuild(); // keep filter/sort semantics as rows stream in
        RaiseData();
    }

    public void ReplaceRows(List<string?[]> rows)
    {
        Rows.Clear();
        Rows.AddRange(rows);
        Rebuild();
        RaiseData();
    }

    public void SetColumns(List<GridColumn> cols)
    {
        _columns = cols;
        SchemaChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseData() => DataChanged?.Invoke(this, EventArgs.Empty);
    public void RaiseSchema() => SchemaChanged?.Invoke(this, EventArgs.Empty);

    public string? QuickFilter
    {
        get => _filter;
        set { _filter = string.IsNullOrWhiteSpace(value) ? null : value; Rebuild(); RaiseData(); }
    }

    public void SortBy(int col, int dir)
    {
        foreach (var c in _columns) c.Sort = 0;
        _sortCol = dir == 0 ? -1 : col;
        _sortDir = dir;
        if (_sortCol >= 0) _columns[col].Sort = dir;
        Rebuild();
        RaiseData();
    }

    protected void Rebuild()
    {
        if (_filter == null && _sortCol < 0) { _view = null; return; }
        IEnumerable<int> idx = Enumerable.Range(0, Rows.Count);
        if (_filter != null)
        {
            var f = _filter;
            idx = idx.Where(i => Rows[i].Any(v => v != null && v.Contains(f, StringComparison.OrdinalIgnoreCase)));
        }
        var arr = idx.ToArray();
        if (_sortCol >= 0)
        {
            var c = _columns[_sortCol];
            var col = _sortCol;
            Comparison<int> cmp;
            if (c.IsNumeric)
            {
                var keys = new double[Rows.Count];
                foreach (var i in arr) keys[i] = Rows[i][col] is { } s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : double.NegativeInfinity;
                cmp = (a, b) => keys[a].CompareTo(keys[b]);
            }
            else cmp = (a, b) => string.Compare(Rows[a][col], Rows[b][col], StringComparison.CurrentCultureIgnoreCase);
            var sorted = arr.ToList();
            // stable sort
            sorted = _sortDir > 0 ? sorted.OrderBy(i => i, Comparer<int>.Create(cmp)).ToList() : sorted.OrderByDescending(i => i, Comparer<int>.Create(cmp)).ToList();
            arr = sorted.ToArray();
        }
        _view = arr;
    }
}
