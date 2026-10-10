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
        Grid.HeaderClicked += (_, e) =>
        {
            var vm = Vm;
            if (vm?.DataSource == null) return;
            _ = vm.SortByAsync(vm.DataSource.Columns[e.Column].Name, e.Modifiers.HasFlag(KeyModifiers.Shift));
        };
        Grid.CellDoubleClicked += (_, e) => OnCellDoubleClicked(e.Row, e.Column);
        Grid.ContextMenuBuilding += (_, e) => BuildCellMenu(e);
        KeyDown += (_, e) => { if (e.Key == Key.F5) { Vm?.LoadCommand.Execute(null); e.Handled = true; } };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (Vm == null) return;
        Vm.PropertyChanged += (_, p) =>
        {
            if (p.PropertyName == nameof(TableDocumentViewModel.Ddl)) DdlEditor.Text = Vm.Ddl;
        };
        DdlEditor.Text = Vm.Ddl;
        OnAttachedVm(Vm);
    }

    protected virtual void OnAttachedVm(TableDocumentViewModel vm) { }

    protected virtual async void OnCellDoubleClicked(int row, int col)
    {
        var src = Grid.Source;
        if (src == null) return;
        await CellViewer.Show(src.Columns[col], src.GetCell(row, col), editable: false);
    }

    protected virtual void BuildCellMenu(GridContextEventArgs e)
    {
        var vm = Vm;
        var src = Grid.Source;
        if (vm == null || src == null || e.Row < 0 || e.Column < 0) return;
        var col = src.Columns[e.Column];
        var value = src.GetCell(e.Row, e.Column);
        string Short(string? v) => v == null ? "NULL" : v.Length > 24 ? v[..24] + "…" : v;
        var items = new List<Control>();
        var view = new MenuItem { Header = "View value…" };
        view.Click += (_, _) => OnCellDoubleClicked(e.Row, e.Column);
        items.Add(view);
        var filter = new MenuItem { Header = "Filter" };
        void F(string header, string op)
        {
            var mi = new MenuItem { Header = header };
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
            var mi = new MenuItem { Header = $"Open referenced row in {fk.RefTable}" };
            mi.Click += (_, _) => _ = vm.OpenReferencedAsync(fk, ValueOf);
            items.Add(mi);
        }
        foreach (var r in vm.ReferencesTo(col.Name))
        {
            var mi = new MenuItem { Header = $"Show referencing rows in {r.RefTable} ({r.Columns})" };
            mi.Click += (_, _) => _ = vm.OpenReferencingAsync(r, ValueOf);
            items.Add(mi);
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
