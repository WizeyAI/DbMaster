using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DbMaster.Core.Transfer;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Controls.Data;

public sealed class GridCellEventArgs(int row, int column) : EventArgs
{
    public int Row { get; } = row;
    public int Column { get; } = column;
}

public sealed class GridHeaderEventArgs(int column, ModifierKeys modifiers) : EventArgs
{
    public int Column { get; } = column;
    public ModifierKeys Modifiers { get; } = modifiers;
}

public sealed class GridContextEventArgs(int row, int column, ContextMenu menu) : EventArgs
{
    public int Row { get; } = row;
    public int Column { get; } = column;
    public ContextMenu Menu { get; } = menu;
}

/// <summary>
/// A virtualized, custom-drawn data grid. Only the visible cells are drawn, so scrolling stays smooth with
/// millions of rows. Composed of a drawing surface plus two scroll bars; in-place editing uses a TextBox overlay.
/// </summary>
public sealed class DataGridView : Grid
{
    private readonly GridSurface _surface;
    private readonly ScrollBar _v;
    private readonly ScrollBar _h;

    public DataGridView()
    {
        this.Cols("*,Auto");
        this.Rows("*,Auto");
        _surface = new GridSurface(this);
        _v = new ScrollBar { Orientation = Orientation.Vertical, Visibility = Visibility.Collapsed };
        _h = new ScrollBar { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        SetColumn(_v, 1);
        SetRow(_h, 1);
        Children.Add(_surface);
        Children.Add(_v);
        Children.Add(_h);
        _v.ValueChanged += (_, _) => _surface.SetOffset(_h.Value, _v.Value);
        _h.ValueChanged += (_, _) => _surface.SetOffset(_h.Value, _v.Value);
        ClipToBounds = true;
        System.Windows.Automation.AutomationProperties.SetName(this, "Data grid");
        System.Windows.Automation.AutomationProperties.SetHelpText(this, "Arrow keys move between cells, Ctrl+C copies, F2 edits when editing is available.");
        Loaded += (_, _) =>
        {
            AppServices.SettingsChanged -= ApplySettings;
            if (FollowSettings) { ApplySettings(); AppServices.SettingsChanged += ApplySettings; }
        };
        Unloaded += (_, _) => AppServices.SettingsChanged -= ApplySettings;
    }

    /// <summary>When true (default) font size, density, stripes, row numbers and NULL text follow the app settings.</summary>
    public bool FollowSettings { get; set; } = true;

    public void ApplySettings()
    {
        var s = AppServices.Settings;
        NullText = string.IsNullOrEmpty(s.NullDisplay) ? "NULL" : s.NullDisplay;
        AlternateRows = s.AlternateRowColors;
        ShowRowNumbers = s.ShowRowNumbers;
        CellFontSize = Math.Clamp(s.GridFontSize, 9, 24);
        Compact = s.Density == DbMaster.Core.Settings.Density.Compact;
        _surface.InvalidateMetrics();
        UpdateScroll();
        _surface.Invalidate();
    }

    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(IGridSource), typeof(DataGridView),
        new PropertyMetadata(null, (d, e) => ((DataGridView)d).OnSourceChanged(e.OldValue as IGridSource, e.NewValue as IGridSource)));
    public IGridSource? Source { get => (IGridSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    public static readonly DependencyProperty FrozenColumnsProperty = DependencyProperty.Register(nameof(FrozenColumns), typeof(int), typeof(DataGridView),
        new PropertyMetadata(0, (d, _) => ((DataGridView)d)._surface.Invalidate()));
    public int FrozenColumns { get => (int)GetValue(FrozenColumnsProperty); set => SetValue(FrozenColumnsProperty, value); }

    public static readonly DependencyProperty ShowTypesInHeaderProperty = DependencyProperty.Register(nameof(ShowTypesInHeader), typeof(bool), typeof(DataGridView),
        new PropertyMetadata(true, (d, _) => ((DataGridView)d).OnMetricsChanged()));
    public bool ShowTypesInHeader { get => (bool)GetValue(ShowTypesInHeaderProperty); set => SetValue(ShowTypesInHeaderProperty, value); }

    public static readonly DependencyProperty CellFontSizeProperty = DependencyProperty.Register(nameof(CellFontSize), typeof(double), typeof(DataGridView),
        new PropertyMetadata(12.5, (d, _) => ((DataGridView)d).OnMetricsChanged()));
    public double CellFontSize { get => (double)GetValue(CellFontSizeProperty); set => SetValue(CellFontSizeProperty, value); }

    public static readonly DependencyProperty CompactProperty = DependencyProperty.Register(nameof(Compact), typeof(bool), typeof(DataGridView),
        new PropertyMetadata(false, (d, _) => ((DataGridView)d).OnMetricsChanged()));
    public bool Compact { get => (bool)GetValue(CompactProperty); set => SetValue(CompactProperty, value); }

    public string NullText { get; set; } = "NULL";
    public bool AlternateRows { get; set; } = true;
    public bool ShowRowNumbers { get; set; } = true;
    public string? TableNameForCopy { get; set; }

    public event EventHandler<GridHeaderEventArgs>? HeaderClicked;
    public event EventHandler<GridCellEventArgs>? CellDoubleClicked;
    public event EventHandler<GridCellEventArgs>? CurrentCellChanged;
    public event EventHandler<GridCellEventArgs>? CellEditCommitted;
    /// <summary>Raised before the context menu opens so the owner can add items for the clicked cell.</summary>
    public event EventHandler<GridContextEventArgs>? ContextMenuBuilding;
    public event EventHandler? DeleteRequested;
    public event EventHandler? InsertRequested;

    public int CurrentRow => _surface.FocusRow;
    public int CurrentColumn => _surface.FocusCol;
    public (int r0, int c0, int r1, int c1) Selection => _surface.SelectionRect;
    /// <summary>Selected columns in view order (Ctrl+click picks columns that are not next to each other).</summary>
    public IReadOnlyList<int> SelectedColumns => _surface.SelectedColumns;
    /// <summary>Adds or removes a column from the selection, as Ctrl+click on its header (allRows) or on a cell does.</summary>
    public void ToggleColumn(int column, bool allRows = true) => _surface.ToggleColumn(column, allRows);
    public bool IsEditing => _surface.IsEditing;
    public double LastRenderMs => _surface.LastRenderMs;

    private void OnSourceChanged(IGridSource? o, IGridSource? n)
    {
        if (o != null) { o.DataChanged -= OnData; o.SchemaChanged -= OnSchema; }
        if (n != null) { n.DataChanged += OnData; n.SchemaChanged += OnSchema; }
        _surface.ResetForSource();
        UpdateScroll();
    }

    private void OnMetricsChanged()
    {
        _surface.InvalidateMetrics();
        UpdateScroll();
    }

    private void OnData(object? s, EventArgs e) => UiThread.Post(() => { _surface.ClampSelection(); UpdateScroll(); _surface.Invalidate(); }, DispatcherPriority.Render);
    private void OnSchema(object? s, EventArgs e) => UiThread.Post(() => { _surface.ResetForSource(); UpdateScroll(); }, DispatcherPriority.Render);

    internal void UpdateScroll()
    {
        var src = Source;
        double rh = _surface.RowHeight;
        double vp = Math.Max(0, _surface.ActualHeight - _surface.HeaderHeight);
        double total = (src?.RowCount ?? 0) * rh;
        _v.ViewportSize = vp;
        _v.Maximum = Math.Max(0, total - vp + rh);
        _v.SmallChange = rh;
        _v.LargeChange = Math.Max(rh, vp - rh);
        _v.Visibility = UiKit.Vis(_v.Maximum > 0);
        double hvp = Math.Max(0, _surface.ActualWidth - _surface.GutterWidth);
        double htotal = _surface.TotalColumnsWidth;
        _h.ViewportSize = hvp;
        _h.Maximum = Math.Max(0, htotal - hvp + 20);
        _h.SmallChange = 40;
        _h.LargeChange = Math.Max(40, hvp - 40);
        _h.Visibility = UiKit.Vis(_h.Maximum > 0);
        // RangeBase coerces Value into the new range (and raises ValueChanged when that moves it)
        if (_v.Value > _v.Maximum) _v.Value = _v.Maximum;
        if (_h.Value > _h.Maximum) _h.Value = _h.Maximum;
    }

    internal void ScrollTo(double h, double v)
    {
        _h.Value = Math.Clamp(h, 0, _h.Maximum);
        _v.Value = Math.Clamp(v, 0, _v.Maximum);
    }

    internal double VMax => _v.Maximum;
    internal double HMax => _h.Maximum;

    internal void RaiseHeaderClicked(int c, ModifierKeys m) => HeaderClicked?.Invoke(this, new GridHeaderEventArgs(c, m));
    internal void RaiseDoubleClick(int r, int c) => CellDoubleClicked?.Invoke(this, new GridCellEventArgs(r, c));
    internal void RaiseCurrent(int r, int c) => CurrentCellChanged?.Invoke(this, new GridCellEventArgs(r, c));
    internal void RaiseEditCommitted(int r, int c) => CellEditCommitted?.Invoke(this, new GridCellEventArgs(r, c));
    internal void RaiseDelete() => DeleteRequested?.Invoke(this, EventArgs.Empty);
    internal void RaiseInsert() => InsertRequested?.Invoke(this, EventArgs.Empty);

    internal void BuildContextMenu(GridContextEventArgs e) => ContextMenuBuilding?.Invoke(this, e);

    public void SelectCell(int row, int col, bool scroll = true) => _surface.Select(row, col, false, scroll);
    public void SelectAll() => _surface.SelectAllCells();
    public void BeginEdit(string? initialText = null) => _surface.BeginEdit(initialText);
    public void CommitEdit() => _surface.CommitEdit();
    public void CancelEdit() => _surface.CancelEdit();
    public void FocusGrid() => _surface.Focus();
    public void AutoSizeColumns() { _surface.AutoSize(force: true); UpdateScroll(); _surface.Invalidate(); }
    public void Refresh() { _surface.Invalidate(); UpdateScroll(); }

    public IEnumerable<int> SelectedRows()
    {
        var (r0, _, r1, _) = Selection;
        if (r0 < 0) yield break;
        for (int r = r0; r <= r1; r++) yield return r;
    }

    /// <summary>Selected cells as rows of strings, in view order.</summary>
    public (List<FormatColumn> cols, List<string?[]> rows) GetSelectionData(bool wholeRows = false)
    {
        var src = Source;
        var cols = new List<FormatColumn>();
        var rows = new List<string?[]>();
        if (src == null || src.RowCount == 0) return (cols, rows);
        var (r0, _, r1, _) = Selection;
        if (r0 < 0) return (cols, rows);
        var picked = wholeRows ? Enumerable.Range(0, src.Columns.Count).ToArray() : SelectedColumns;
        foreach (var c in picked) cols.Add(src.Columns[c].ToFormat());
        for (int r = r0; r <= r1; r++)
        {
            var row = new string?[picked.Count];
            for (int i = 0; i < picked.Count; i++) row[i] = src.GetCell(r, picked[i]);
            rows.Add(row);
        }
        return (cols, rows);
    }

    public async Task CopyAsync(TextFormat format, bool headers, bool wholeRows = false)
    {
        var (cols, rows) = GetSelectionData(wholeRows);
        if (cols.Count == 0) return;
        string text;
        if (format == TextFormat.Tsv && rows.Count == 1 && cols.Count == 1 && !headers) text = rows[0][0] ?? "";
        else text = TextFormats.Format(format, cols, rows, headers, TableNameForCopy ?? "table_name", "");
        await Dialogs.CopyTextAsync(text.TrimEnd('\n'));
    }
}
