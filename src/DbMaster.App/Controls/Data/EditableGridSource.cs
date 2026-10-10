using DbMaster.Core.Editing;

namespace DbMaster.App.Controls.Data;

/// <summary>
/// Grid source that tracks edits (TablePlus model): changed cells are highlighted, new rows are green, deleted rows red,
/// nothing touches the database until the change set is saved. Leading hidden columns (e.g. ctid) are kept but not shown.
/// </summary>
public sealed class EditableGridSource : IGridSource
{
    private sealed class Row
    {
        public string?[] Values = Array.Empty<string?>();
        public string?[]? Original;      // original values for modified rows
        public bool[]? Modified;
        public CellState State;          // Normal / Inserted / Deleted
    }

    private readonly List<Row> _rows;
    private readonly List<GridColumn> _visible;
    private readonly int _hidden;
    public IReadOnlyList<string> AllColumnNames { get; }

    public EditableGridSource(List<GridColumn> allColumns, List<string?[]> rows, int hiddenLeadingColumns)
    {
        _hidden = hiddenLeadingColumns;
        AllColumnNames = allColumns.Select(c => c.Name).ToList();
        _visible = allColumns.Skip(hiddenLeadingColumns).ToList();
        _rows = rows.Select(r => new Row { Values = r }).ToList();
    }

    public IReadOnlyList<GridColumn> Columns => _visible;
    public int RowCount => _rows.Count;
    public bool IsReadOnly { get; set; }
    public event EventHandler? DataChanged;
    public event EventHandler? SchemaChanged;
    public event EventHandler? ChangesChanged;

    public string? GetCell(int row, int col)
    {
        var v = _rows[row].Values[col + _hidden];
        return v == ChangeSet.Default ? "DEFAULT" : v;
    }

    public string? GetRaw(int row, int allColumnIndex) => _rows[row].Values[allColumnIndex];
    public string?[] GetRowValues(int row) => _rows[row].Values;

    public CellState GetRowState(int row) => _rows[row].State;

    public CellState GetCellState(int row, int col)
    {
        var r = _rows[row];
        if (r.State != CellState.Normal) return r.State;
        return r.Modified != null && r.Modified[col + _hidden] ? CellState.Modified : CellState.Normal;
    }

    public bool SetCell(int row, int col, string? value)
    {
        if (IsReadOnly || _visible[col].IsReadOnly) return false;
        var r = _rows[row];
        if (r.State == CellState.Deleted) return false;
        int i = col + _hidden;
        if (r.State == CellState.Normal)
        {
            r.Original ??= (string?[])r.Values.Clone();
            r.Modified ??= new bool[r.Values.Length];
            r.Modified[i] = !Equals(r.Original[i], value);
            if (!r.Modified.Any(m => m)) { r.Original = null; r.Modified = null; }
        }
        r.Values[i] = value;
        Changed();
        return true;
    }

    public int AddRow(int at, string?[]? copyFrom = null)
    {
        var values = new string?[AllColumnNames.Count];
        if (copyFrom != null) Array.Copy(copyFrom, values, values.Length);
        else for (int i = 0; i < values.Length; i++) values[i] = ChangeSet.Default;
        for (int i = 0; i < _hidden; i++) values[i] = null;
        at = Math.Clamp(at, 0, _rows.Count);
        _rows.Insert(at, new Row { Values = values, State = CellState.Inserted });
        Changed();
        return at;
    }

    public void DeleteRows(IEnumerable<int> rows)
    {
        foreach (var i in rows.OrderByDescending(x => x))
        {
            if (i < 0 || i >= _rows.Count) continue;
            var r = _rows[i];
            if (r.State == CellState.Inserted) _rows.RemoveAt(i);
            else
            {
                if (r.Original != null) { r.Values = r.Original; r.Original = null; r.Modified = null; }
                r.State = r.State == CellState.Deleted ? CellState.Normal : CellState.Deleted;
            }
        }
        Changed();
    }

    public void RevertRow(int row)
    {
        var r = _rows[row];
        if (r.State == CellState.Inserted) { _rows.RemoveAt(row); Changed(); return; }
        if (r.Original != null) r.Values = r.Original;
        r.Original = null;
        r.Modified = null;
        r.State = CellState.Normal;
        Changed();
    }

    public bool HasChanges => _rows.Any(r => r.State != CellState.Normal || r.Modified != null);
    public int ChangeCount => _rows.Count(r => r.State != CellState.Normal || r.Modified != null);

    /// <summary>Builds row changes; Tag holds the row object so results can be written back.</summary>
    public List<RowChange> BuildChanges(RowIdentity id, Func<string, bool>? isWritable = null)
    {
        var list = new List<RowChange>();
        foreach (var r in _rows)
        {
            if (r.State == CellState.Inserted)
            {
                var c = new RowChange { Kind = ChangeKind.Insert, Tag = r };
                for (int i = _hidden; i < AllColumnNames.Count; i++)
                    if (r.Values[i] != ChangeSet.Default && (isWritable?.Invoke(AllColumnNames[i]) ?? true)) c.Values[AllColumnNames[i]] = r.Values[i];
                list.Add(c);
            }
            else if (r.State == CellState.Deleted)
            {
                var c = new RowChange { Kind = ChangeKind.Delete, Tag = r };
                FillKey(c, r.Values, id);
                list.Add(c);
            }
            else if (r.Modified != null)
            {
                var c = new RowChange { Kind = ChangeKind.Update, Tag = r };
                FillKey(c, r.Original!, id);
                for (int i = _hidden; i < AllColumnNames.Count; i++)
                    if (r.Modified[i]) c.Values[AllColumnNames[i]] = r.Values[i];
                list.Add(c);
            }
        }
        return list;
    }

    private void FillKey(RowChange c, string?[] values, RowIdentity id)
    {
        if (id.UseCtid) { c.Key["ctid"] = values[AllColumnNames.ToList().IndexOf("__dbm_ctid")]; return; }
        foreach (var k in id.KeyColumns)
        {
            int i = AllColumnNames.ToList().IndexOf(k);
            c.Key[k] = i >= 0 ? values[i] : null;
        }
    }

    /// <summary>After a successful save: deleted rows disappear, others take the values the server returned.</summary>
    public void AcceptChanges(IReadOnlyList<RowChange> changes, IReadOnlyList<string?[]?> returned, IReadOnlyList<string> returnedColumns)
    {
        // One returned entry per executed statement, in order (null for DELETE).
        for (int ci = 0; ci < changes.Count; ci++)
        {
            var c = changes[ci];
            var row = (Row)c.Tag!;
            if (c.Kind == ChangeKind.Delete) { _rows.Remove(row); continue; }
            var ret = ci < returned.Count ? returned[ci] : null;
            if (ret != null)
                for (int k = 0; k < returnedColumns.Count; k++)
                {
                    var name = returnedColumns[k] == "ctid" ? "__dbm_ctid" : returnedColumns[k];
                    int idx = AllColumnNames.ToList().IndexOf(name);
                    if (idx >= 0) row.Values[idx] = ret[k];
                }
            row.State = CellState.Normal;
            row.Original = null;
            row.Modified = null;
        }
        // statements skipped (no-op updates) still need their flags cleared
        foreach (var r in _rows.Where(r => r.State == CellState.Inserted || r.Modified != null)) { r.State = CellState.Normal; r.Original = null; r.Modified = null; }
        Changed();
    }

    public void DiscardChanges()
    {
        for (int i = _rows.Count - 1; i >= 0; i--)
        {
            var r = _rows[i];
            if (r.State == CellState.Inserted) { _rows.RemoveAt(i); continue; }
            if (r.Original != null) r.Values = r.Original;
            r.Original = null;
            r.Modified = null;
            r.State = CellState.Normal;
        }
        Changed();
    }

    private void Changed()
    {
        DataChanged?.Invoke(this, EventArgs.Empty);
        ChangesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void RaiseSchema() => SchemaChanged?.Invoke(this, EventArgs.Empty);
}
