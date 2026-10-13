// STUB: replaced by the WPF port of the grid (DataGridView + GridSurface). Same public API as the Avalonia version.
using System.Windows.Controls;
using System.Windows.Input;
using DbMaster.Core.Transfer;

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

public sealed class DataGridView : Grid
{
    public static readonly System.Windows.DependencyProperty SourceProperty = System.Windows.DependencyProperty.Register(nameof(Source), typeof(IGridSource), typeof(DataGridView));
    public IGridSource? Source { get => (IGridSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public static readonly System.Windows.DependencyProperty ShowTypesInHeaderProperty = System.Windows.DependencyProperty.Register(nameof(ShowTypesInHeader), typeof(bool), typeof(DataGridView), new System.Windows.PropertyMetadata(true));
    public bool ShowTypesInHeader { get => (bool)GetValue(ShowTypesInHeaderProperty); set => SetValue(ShowTypesInHeaderProperty, value); }
    public int FrozenColumns { get; set; }
    public double CellFontSize { get; set; } = 12.5;
    public bool Compact { get; set; }
    public bool FollowSettings { get; set; } = true;
    public string NullText { get; set; } = "NULL";
    public bool AlternateRows { get; set; } = true;
    public bool ShowRowNumbers { get; set; } = true;
    public string? TableNameForCopy { get; set; }
    public event EventHandler<GridHeaderEventArgs>? HeaderClicked;
    public event EventHandler<GridCellEventArgs>? CellDoubleClicked;
    public event EventHandler<GridCellEventArgs>? CurrentCellChanged;
    public event EventHandler<GridCellEventArgs>? CellEditCommitted;
    public event EventHandler<GridContextEventArgs>? ContextMenuBuilding;
    public event EventHandler? DeleteRequested;
    public event EventHandler? InsertRequested;
    public int CurrentRow => -1;
    public int CurrentColumn => -1;
    public (int r0, int c0, int r1, int c1) Selection => (-1, -1, -1, -1);
    public IReadOnlyList<int> SelectedColumns => Array.Empty<int>();
    public bool IsEditing => false;
    public double LastRenderMs => 0;
    public void ApplySettings() { }
    public void ToggleColumn(int column, bool allRows = true) { }
    public void SelectCell(int row, int col, bool scroll = true) { }
    public void SelectAll() { }
    public void BeginEdit(string? initialText = null) { }
    public void CommitEdit() { }
    public void CancelEdit() { }
    public void FocusGrid() { }
    public void AutoSizeColumns() { }
    public void Refresh() { }
    public IEnumerable<int> SelectedRows() => Array.Empty<int>();
    public (List<FormatColumn> cols, List<string?[]> rows) GetSelectionData(bool wholeRows = false) => (new(), new());
    public Task CopyAsync(TextFormat format, bool headers, bool wholeRows = false) => Task.CompletedTask;
    private void Unused() { HeaderClicked?.Invoke(this, null!); CellDoubleClicked?.Invoke(this, null!); CurrentCellChanged?.Invoke(this, null!); CellEditCommitted?.Invoke(this, null!); ContextMenuBuilding?.Invoke(this, null!); DeleteRequested?.Invoke(this, null!); InsertRequested?.Invoke(this, null!); }
}
