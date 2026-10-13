using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Controls;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Tools;

public sealed partial class QueryBuilderViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public QueryBuilderModel Model { get; } = new();
    private List<ForeignKeyLink> _fks = new();
    public List<string> Schemas { get; private set; } = new();
    public List<DbObject> Available { get; private set; } = new();

    [ObservableProperty] private string _schema;
    [ObservableProperty] private string _sql = "";
    [ObservableProperty] private string? _error;

    /// <summary>Raised when tables, joins, columns or filters are added/removed (the view rebuilds those sections).</summary>
    public event Action? StructureChanged;
    public event Action? AvailableChanged;

    public QueryBuilderViewModel(DbTarget target, string schema)
    {
        Target = target;
        _schema = schema;
        Title = "Query builder";
        Subtitle = target.Label;
        Icon = MaterialIconKind.VectorLink;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override IBrush? AccentBrush => ColorOf(Target.Profile);
    private CatalogService Cat => new(Target.Server, Target.Database);

    public async Task InitAsync()
    {
        try
        {
            Schemas = (await Cat.ListSchemasAsync(false)).Select(s => s.Name).ToList();
            _fks = await Cat.ListForeignKeysAsync();
            await LoadAvailableAsync();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    partial void OnSchemaChanged(string value) => _ = LoadAvailableAsync();

    private async Task LoadAvailableAsync()
    {
        try
        {
            Available = (await Cat.ListRelationsAsync(Schema)).ToList();
            AvailableChanged?.Invoke();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public async Task AddTableAsync(DbObject o)
    {
        var cols = (await Cat.ListColumnsAsync(o.Oid)).Select(c => c.Name).ToList();
        var t = Model.AddTable(o.Oid, o.Schema, o.Name, cols, _fks);
        // a table added on its own starts with all of its columns; later tables start empty to keep the result narrow
        if (Model.Tables.Count == 1) foreach (var c in cols.Take(8)) Model.Columns.Add(new QbColumn { Table = t, Column = c });
        Changed(structure: true);
    }

    public void RemoveTable(QbTable t) { Model.RemoveTable(t); Changed(true); }

    public void ToggleColumn(QbTable t, string col, bool on)
    {
        var existing = Model.Columns.FirstOrDefault(c => c.Table == t && c.Column == col);
        if (on && existing == null) Model.Columns.Add(new QbColumn { Table = t, Column = col });
        else if (!on && existing != null) Model.Columns.Remove(existing);
        Changed(true);
    }

    public void RemoveColumn(QbColumn c) { Model.Columns.Remove(c); Changed(true); }

    public void AddFilter()
    {
        var t = Model.Tables.FirstOrDefault();
        if (t == null) return;
        Model.Filters.Add(new QbFilter { Table = t, Column = t.Columns.FirstOrDefault() ?? "" });
        Changed(true);
    }

    public void RemoveFilter(QbFilter f) { Model.Filters.Remove(f); Changed(true); }

    public void Changed(bool structure = false)
    {
        Sql = Model.ToSql();
        if (structure) StructureChanged?.Invoke();
    }

    public void OpenInQuery(bool run)
    {
        var q = Main.OpenQuery(Target.Profile, Target.Database, Sql, "builder.sql");
        if (run) Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = q.RunAsync(true), Avalonia.Threading.DispatcherPriority.Background);
    }
}

public sealed class QueryBuilderView : UserControl
{
    private QueryBuilderViewModel? _vm;
    private readonly ListBox _available = new() { Classes = { "flat", "tree" } };
    private readonly TextBox _search = new() { Classes = { "search" }, PlaceholderText = "Find table" };
    private readonly ComboBox _schema = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly WrapPanel _tables = new() { Margin = new Thickness(10) };
    private readonly StackPanel _joins = new() { Spacing = 4 };
    private readonly StackPanel _columns = new() { Spacing = 3 };
    private readonly StackPanel _filters = new() { Spacing = 3 };
    private readonly SqlEditor _sql = new() { IsReadOnly = true };

    public QueryBuilderView()
    {
        Background = Ui.Res("Bg0");
        _search.TextChanged += (_, _) => FillAvailable();
        _schema.SelectionChanged += (_, _) => { if (_vm != null && _schema.SelectedItem is string s && s != _vm.Schema) _vm.Schema = s; };
        _available.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<DbObject>((o, _) => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0),
            Children = { new AppIcon { Kind = Icons.For(o?.Kind ?? ObjectKind.Table), Width = 15, Height = 15, Foreground = Icons.Tint(o?.Kind ?? ObjectKind.Table) }, new TextBlock { Text = o?.Name, VerticalAlignment = VerticalAlignment.Center } },
        });
        _available.DoubleTapped += (_, _) => { if (_available.SelectedItem is DbObject o) _ = _vm?.AddTableAsync(o); };
        _available.KeyDown += (_, e) => { if (e.Key == Key.Enter && _available.SelectedItem is DbObject o) _ = _vm?.AddTableAsync(o); };

        var leftTop = new StackPanel { Spacing = 6, Margin = new Thickness(8), Children = { _schema, _search, new TextBlock { Text = "Double-click a table to add it. Tables join along foreign keys automatically.", Classes = { "faint" }, FontSize = 11.5, TextWrapping = TextWrapping.Wrap } } };
        var left = new DockPanel { Background = Ui.Res("Bg1") };
        DockPanel.SetDock(leftTop, Dock.Top);
        left.Children.Add(leftTop);
        left.Children.Add(_available);

        Control Section(string title, Control body, Control? action = null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 10, 0, 4) };
            if (action != null) { DockPanel.SetDock(action, Dock.Right); head.Children.Add(action); }
            head.Children.Add(new TextBlock { Text = title, Classes = { "section" }, VerticalAlignment = VerticalAlignment.Center });
            return new StackPanel { Children = { head, body } };
        }
        var distinct = new CheckBox { Content = new TextBlock { Text = "Distinct" } };
        distinct.IsCheckedChanged += (_, _) => { if (_vm != null) { _vm.Model.Distinct = distinct.IsChecked == true; _vm.Changed(); } };
        var limit = new NumericUpDown { Value = 1000, Minimum = 0, Maximum = 10_000_000, Increment = 100, Width = 130, FormatString = "0" };
        limit.ValueChanged += (_, _) => { if (_vm != null) { _vm.Model.Limit = limit.Value is decimal d && d > 0 ? (int)d : null; _vm.Changed(); } };
        var any = new CheckBox { Content = new TextBlock { Text = "Match any filter (OR)" } };
        any.IsCheckedChanged += (_, _) => { if (_vm != null) { _vm.Model.MatchAll = any.IsChecked != true; _vm.Changed(); } };
        var options = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Children = { distinct, any, new TextBlock { Text = "Limit", VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } }, limit } };

        var design = new StackPanel
        {
            Margin = new Thickness(14, 0, 14, 14),
            Children =
            {
                Section("Joins", _joins),
                Section("Columns", _columns),
                Section("Filters", _filters, Ui.Tool(MaterialIconKind.FilterPlusOutline, "Add filter", () => _vm?.AddFilter())),
                Section("Options", options),
            },
        };
        var center = new ScrollViewer { Content = new StackPanel { Children = { _tables, design } } };

        var sqlBar = Ui.Toolbar(
            Ui.Tool(MaterialIconKind.Play, "Run", () => _vm?.OpenInQuery(true)),
            Ui.Tool(MaterialIconKind.FileDocumentEditOutline, "Open in query tab", () => _vm?.OpenInQuery(false)),
            Ui.Tool(MaterialIconKind.ContentCopy, "Copy SQL", () => { if (_vm != null) _ = Dialogs.CopyTextAsync(_vm.Sql); }));
        var sqlPane = new DockPanel();
        DockPanel.SetDock(sqlBar, Dock.Top);
        sqlPane.Children.Add(sqlBar);
        sqlPane.Children.Add(_sql);

        var main = Ui.Split(center, sqlPane, false, "*,Auto,220");
        Content = Ui.Split(new Border { BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = left }, main, true, "240,Auto,*");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) { _vm.StructureChanged -= Rebuild; _vm.AvailableChanged -= FillAvailable; _vm.PropertyChanged -= OnVm; }
        _vm = DataContext as QueryBuilderViewModel;
        if (_vm == null) return;
        _vm.StructureChanged += Rebuild;
        _vm.AvailableChanged += FillAvailable;
        _vm.PropertyChanged += OnVm;
        FillAvailable();
        Rebuild();
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(QueryBuilderViewModel.Sql)) _sql.Text = _vm!.Sql;
    }

    private void FillAvailable()
    {
        if (_vm == null) return;
        _schema.ItemsSource = _vm.Schemas.Count > 0 ? _vm.Schemas : new List<string> { _vm.Schema };
        _schema.SelectedItem = _vm.Schema;
        var f = _search.Text ?? "";
        _available.ItemsSource = _vm.Available.Where(o => f.Length == 0 || o.Name.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void Rebuild()
    {
        var vm = _vm!;
        var m = vm.Model;
        _sql.Text = vm.Sql;

        _tables.Children.Clear();
        if (m.Tables.Count == 0)
            _tables.Children.Add(new TextBlock { Text = "Add tables from the list on the left to start.", Classes = { "faint" }, Margin = new Thickness(4, 8) });
        foreach (var t in m.Tables)
        {
            var cols = new StackPanel { Spacing = 0 };
            foreach (var c in t.Columns)
            {
                var col = c;
                var cb = new CheckBox { Content = new TextBlock { Text = c, FontSize = 12.5 }, IsChecked = m.Columns.Any(x => x.Table == t && x.Column == c), MinHeight = 22, Padding = new Thickness(4, 0) };
                cb.IsCheckedChanged += (_, _) => vm.ToggleColumn(t, col, cb.IsChecked == true);
                cols.Children.Add(cb);
            }
            var alias = new TextBox { Text = t.Alias, Width = 54, Padding = new Thickness(4, 1), MinHeight = 22, FontSize = 12 };
            ToolTip.SetTip(alias, "Alias");
            alias.LostFocus += (_, _) =>
            {
                var a = (alias.Text ?? "").Trim();
                if (a.Length > 0 && a != t.Alias && m.Tables.All(x => x == t || x.Alias != a)) { t.Alias = a; vm.Changed(true); }
                else alias.Text = t.Alias;
            };
            var remove = Ui.Tool(MaterialIconKind.Close, null, () => vm.RemoveTable(t), "Remove table");
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            DockPanel.SetDock(remove, Dock.Right);
            DockPanel.SetDock(alias, Dock.Right);
            head.Children.Add(remove);
            head.Children.Add(alias);
            head.Children.Add(new TextBlock { Text = t.Name, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            _tables.Children.Add(new Border
            {
                Classes = { "card" }, Width = 220, Margin = new Thickness(0, 0, 10, 10), Padding = new Thickness(10, 8),
                Child = new DockPanel { Children = { head.Also(h => DockPanel.SetDock(h, Dock.Top)), new ScrollViewer { MaxHeight = 220, Content = cols } } },
            });
        }

        _joins.Children.Clear();
        if (m.Tables.Count > 1 && m.Joins.Count == 0)
            _joins.Children.Add(new TextBlock { Text = "No foreign key links these tables: they are cross joined. Edit the SQL in a query tab to add a condition.", Classes = { "faint" }, TextWrapping = TextWrapping.Wrap });
        foreach (var j in m.Joins)
        {
            var join = j;
            var kind = new ComboBox { ItemsSource = QbJoin.Kinds, SelectedItem = j.Kind, MinWidth = 120 };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is string k) { join.Kind = k; vm.Changed(); } };
            _joins.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = $"{j.Left.Name} ({j.Left.Alias})", VerticalAlignment = VerticalAlignment.Center }, kind, new TextBlock { Text = $"{j.Right.Name} ({j.Right.Alias})", VerticalAlignment = VerticalAlignment.Center }, new TextBlock { Text = "ON " + j.Condition, Classes = { "faint" }, VerticalAlignment = VerticalAlignment.Center } },
            });
        }

        _columns.Children.Clear();
        if (m.Columns.Count == 0)
            _columns.Children.Add(new TextBlock { Text = "No columns picked: the query selects every column (*).", Classes = { "faint" } });
        foreach (var c in m.Columns)
        {
            var col = c;
            var agg = new ComboBox { ItemsSource = QbColumn.Aggregates, SelectedItem = c.Aggregate, Width = 140 };
            agg.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((s, _) => new TextBlock { Text = string.IsNullOrEmpty(s) ? "(value)" : s });
            agg.SelectionChanged += (_, _) => { col.Aggregate = agg.SelectedItem as string ?? ""; vm.Changed(); };
            var alias = new TextBox { Text = c.Alias, Width = 120, PlaceholderText = "alias" };
            alias.TextChanged += (_, _) => { col.Alias = (alias.Text ?? "").Trim(); vm.Changed(); };
            var sort = new ComboBox { ItemsSource = QbColumn.Sorts, SelectedItem = c.Sort, Width = 100 };
            sort.ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<string>((s, _) => new TextBlock { Text = string.IsNullOrEmpty(s) ? "(no sort)" : s });
            sort.SelectionChanged += (_, _) => { col.Sort = sort.SelectedItem as string ?? ""; vm.Changed(); };
            var output = new CheckBox { Content = new TextBlock { Text = "Show" }, IsChecked = c.Output };
            output.IsCheckedChanged += (_, _) => { col.Output = output.IsChecked == true; vm.Changed(); };
            _columns.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children = { new TextBlock { Text = $"{c.Table.Alias}.{c.Column}", Width = 200, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }, agg, alias, sort, output, Ui.Tool(MaterialIconKind.Close, null, () => vm.RemoveColumn(col), "Remove") },
            });
        }

        _filters.Children.Clear();
        var allCols = m.Tables.SelectMany(t => t.Columns.Select(c => (t, c))).ToList();
        foreach (var f in m.Filters)
        {
            var flt = f;
            var colBox = new ComboBox { ItemsSource = allCols.Select(x => $"{x.t.Alias}.{x.c}").ToList(), SelectedItem = $"{f.Table.Alias}.{f.Column}", Width = 200 };
            colBox.SelectionChanged += (_, _) =>
            {
                var i = colBox.SelectedIndex;
                if (i >= 0) { flt.Table = allCols[i].t; flt.Column = allCols[i].c; vm.Changed(); }
            };
            var op = new ComboBox { ItemsSource = QbFilter.Operators, SelectedItem = f.Operator, Width = 120 };
            var value = new TextBox { Text = f.Value, Width = 220, PlaceholderText = "value" };
            op.SelectionChanged += (_, _) => { flt.Operator = op.SelectedItem as string ?? "="; value.IsEnabled = !flt.Operator.StartsWith("IS "); vm.Changed(); };
            value.TextChanged += (_, _) => { flt.Value = value.Text ?? ""; vm.Changed(); };
            _filters.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { colBox, op, value, Ui.Tool(MaterialIconKind.Close, null, () => vm.RemoveFilter(flt), "Remove filter") } });
        }
    }
}

internal static class ControlExt
{
    public static T Also<T>(this T c, Action<T> a) { a(c); return c; }
}
