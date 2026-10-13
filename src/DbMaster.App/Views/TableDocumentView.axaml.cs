using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMaster.App.Controls.Data;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class TableDocumentView : UserControl
{
    protected TableDocumentViewModel? Vm => DataContext as TableDocumentViewModel;

    public TableDocumentView()
    {
        InitializeComponent();
        // WHERE / ORDER BY move to their own line when the window is too narrow to fit them beside the buttons.
        // Size changes of the bar and of the button groups beside it are enough (LayoutUpdated would run this after
        // every layout pass anywhere in the window, once per open table tab).
        DataToolbar.SizeChanged += (_, _) => LayoutFilterBar();
        foreach (var c in DataToolbar.Children.OfType<Control>().Where(c => c != FilterBar))
            c.SizeChanged += (_, _) => LayoutFilterBar();
        Grid.HeaderClicked += (_, e) =>
        {
            var vm = Vm;
            if (vm?.DataSource == null) return;
            _ = vm.SortByAsync(vm.DataSource.Columns[e.Column].Name, e.Modifiers.HasFlag(KeyModifiers.Shift));
        };
        Grid.CellDoubleClicked += (_, e) => OnCellDoubleClicked(e.Row, e.Column);
        Grid.ContextMenuBuilding += (_, e) => BuildCellMenu(e);
        Grid.DeleteRequested += (_, _) => OnDeleteRows(null, new RoutedEventArgs());
        Grid.InsertRequested += (_, _) => OnAddRow(null, new RoutedEventArgs());
        AddHandler(KeyDownEvent, (_, e) =>
        {
            bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (e.Key == Key.F5) { Vm?.LoadCommand.Execute(null); e.Handled = true; }
            else if (ctrl && e.Key == Key.S && Vm?.HasChanges == true) { Vm.SaveChangesCommand.Execute(null); e.Handled = true; }
            else if (ctrl && e.Key == Key.D0 && Vm?.CanEdit == true && !Grid.IsEditing) { OnSetNull(null, new RoutedEventArgs()); e.Handled = true; }
            else if (ctrl && e.Key == Key.Z && Vm?.CanEdit == true && !Grid.IsEditing && Grid.CurrentRow >= 0) { Vm.RevertRow(Grid.CurrentRow); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private void LayoutFilterBar()
    {
        var left = DataToolbar.Children[0].DesiredSize.Width;
        var right = DataToolbar.Children.OfType<Control>().Last().DesiredSize.Width;
        bool wrap = DataToolbar.Bounds.Width - left - right < 380;
        // the spanning row would otherwise take the (overflowing) width of all three columns
        var width = wrap ? Math.Max(200, DataToolbar.Bounds.Width - 8) : double.NaN;
        if (!width.Equals(FilterBar.Width)) { FilterBar.Width = width; FilterBar.HorizontalAlignment = wrap ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch; }
        if (wrap == (Avalonia.Controls.Grid.GetRow(FilterBar) == 1)) return;
        Avalonia.Controls.Grid.SetRow(FilterBar, wrap ? 1 : 0);
        Avalonia.Controls.Grid.SetColumn(FilterBar, wrap ? 0 : 1);
        Avalonia.Controls.Grid.SetColumnSpan(FilterBar, wrap ? 3 : 1);
        FilterBar.Margin = wrap ? new Avalonia.Thickness(4, 4, 4, 2) : new Avalonia.Thickness(4, 0);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_attached != null) _attached.PropertyChanged -= OnVmPropertyChanged;
        _attached = Vm;
        if (Vm == null) return;
        Vm.PropertyChanged += OnVmPropertyChanged;
        DdlEditor.Text = Vm.Ddl;
        OnAttachedVm(Vm);
    }

    private TableDocumentViewModel? _attached;

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs p)
    {
        if (p.PropertyName == nameof(TableDocumentViewModel.Ddl) && sender is TableDocumentViewModel vm && vm == _attached) DdlEditor.Text = vm.Ddl;
    }

    protected virtual void OnAttachedVm(TableDocumentViewModel vm) { }

    protected virtual async void OnCellDoubleClicked(int row, int col)
    {
        var src = Grid.Source;
        if (src == null) return;
        var value = src.GetCell(row, col);
        var column = src.Columns[col];
        if (Vm?.CanEdit == true && !column.IsReadOnly)
        {
            // Short single-line values edit in place; long, multi-line or JSON values open the editor window.
            if (value == null || (value.Length < 200 && !value.Contains('\n') && !column.IsJson)) { Grid.BeginEdit(); return; }
            var (changed, v) = await CellViewer.Show(column, value, editable: true);
            if (changed) src.SetCell(row, col, v);
            return;
        }
        await CellViewer.Show(column, value, editable: false);
    }

    private IEnumerable<(int, int)> SelectedCells()
    {
        var (r0, c0, r1, c1) = Grid.Selection;
        if (r0 < 0) yield break;
        for (int r = r0; r <= r1; r++) for (int c = c0; c <= c1; c++) yield return (r, c);
    }

    private void OnAddRow(object? sender, RoutedEventArgs e)
    {
        if (Vm == null) return;
        var at = Vm.AddRow(Grid.CurrentRow);
        if (at >= 0) { Grid.SelectCell(at, 0); Grid.FocusGrid(); }
    }

    private void OnDuplicateRow(object? sender, RoutedEventArgs e)
    {
        if (Vm == null || Grid.CurrentRow < 0) return;
        var at = Vm.AddRow(Grid.CurrentRow, duplicate: true);
        if (at >= 0) { Grid.SelectCell(at, 0); Grid.FocusGrid(); }
    }

    private void OnDeleteRows(object? sender, RoutedEventArgs e) => Vm?.DeleteRows(Grid.SelectedRows().ToList());
    private void OnSetNull(object? sender, RoutedEventArgs e) => Vm?.SetCells(SelectedCells().ToList(), null);

    protected virtual void BuildCellMenu(GridContextEventArgs e)
    {
        var vm = Vm;
        var src = Grid.Source;
        if (vm == null || src == null || e.Row < 0 || e.Column < 0) return;
        var col = src.Columns[e.Column];
        var value = src.GetCell(e.Row, e.Column);
        string Short(string? v) => v == null ? "NULL" : v.Length > 24 ? v[..24] + "…" : v;
        var items = new List<Control>();
        var view = new MenuItem { Header = "View value…".Replace("_", "__") };
        view.Click += (_, _) => OnCellDoubleClicked(e.Row, e.Column);
        items.Add(view);
        var filter = new MenuItem { Header = "Filter".Replace("_", "__") };
        void F(string header, string op)
        {
            var mi = new MenuItem { Header = header.Replace("_", "__") };
            mi.Click += (_, _) => _ = vm.FilterByCellAsync(col.Name, value, op);
            filter.Items.Add(mi);
        }
        F($"{col.Name} = {Short(value)}", "eq");
        F($"{col.Name} <> {Short(value)}", "ne");
        if (value != null) { F($"{col.Name} > {Short(value)}", "gt"); F($"{col.Name} < {Short(value)}", "lt"); F($"{col.Name} contains {Short(value)}", "like"); }
        F($"{col.Name} IS NULL", "null");
        F($"{col.Name} IS NOT NULL", "notnull");
        items.Add(filter);
        string? ValueOf(string name)
        {
            for (int i = 0; i < src.Columns.Count; i++) if (src.Columns[i].Name == name) return src.GetCell(e.Row, i);
            return null;
        }
        foreach (var fk in vm.ForeignKeysFor(col.Name))
        {
            var mi = new MenuItem { Header = $"Open referenced row in {fk.RefTable}".Replace("_", "__") };
            mi.Click += (_, _) => _ = vm.OpenReferencedAsync(fk, ValueOf);
            items.Add(mi);
        }
        foreach (var r in vm.ReferencesTo(col.Name))
        {
            var mi = new MenuItem { Header = $"Show referencing rows in {r.RefTable} ({r.Columns})".Replace("_", "__") };
            mi.Click += (_, _) => _ = vm.OpenReferencingAsync(r, ValueOf);
            items.Add(mi);
        }
        if (vm.CanEdit)
        {
            items.Add(new Separator());
            MenuItem Act(string header, Action a, string? gesture = null)
            {
                var mi = new MenuItem { Header = header.Replace("_", "__") };
                if (gesture != null) mi.InputGesture = KeyGesture.Parse(gesture);
                mi.Click += (_, _) => a();
                return mi;
            }
            items.Add(Act("Edit cell", () => Grid.BeginEdit(), "F2"));
            items.Add(Act("Set NULL", () => vm.SetCells(SelectedCells().ToList(), null), "Ctrl+D0"));
            items.Add(Act("Set DEFAULT (new rows)", () => vm.SetCells(SelectedCells().ToList(), DbMaster.Core.Editing.ChangeSet.Default)));
            items.Add(Act("Add row", () => OnAddRow(null, new RoutedEventArgs()), "Insert"));
            items.Add(Act("Duplicate row", () => OnDuplicateRow(null, new RoutedEventArgs())));
            items.Add(Act("Delete / undelete row(s)", () => OnDeleteRows(null, new RoutedEventArgs()), "Delete"));
            items.Add(Act("Revert row", () => vm.RevertRow(e.Row), "Ctrl+Z"));
        }
        items.Add(new Separator());
        for (int i = 0; i < items.Count; i++) e.Menu.Items.Insert(i, items[i]);
    }

    private void OnWhereKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { Vm?.ApplyFilterCommand.Execute(null); e.Handled = true; }
    }

    private async void OnCopyDdl(object? sender, RoutedEventArgs e)
    {
        if (Vm != null) await Services.Dialogs.CopyTextAsync(Vm.Ddl);
    }
}
