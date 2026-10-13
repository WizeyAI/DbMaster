using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Tools;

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
        Icon = IconKind.VectorLink;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override Brush? AccentBrush => ColorOf(Target.Profile);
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
        if (run) UiThread.Post(() => _ = q.RunAsync(true), DispatcherPriority.Background);
    }
}

public sealed class QueryBuilderView : UserControl
{
    private QueryBuilderViewModel? _vm;
    private readonly ListBox _available = new ListBox().Styled("FlatList");
    private readonly TextBox _search = new TextBox().Hint("Find table");
    private readonly ComboBox _schema = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly WrapPanel _tables = new() { Margin = new Thickness(10) };
    private readonly Stack _joins = new() { Spacing = 4 };
    private readonly Stack _columns = new() { Spacing = 3 };
    private readonly Stack _filters = new() { Spacing = 3 };
    private readonly SqlEditor _sql = new() { IsReadOnly = true };
    private bool _syncing;

    public QueryBuilderView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        _search.TextChanged += (_, _) => FillAvailable();
        _schema.SelectionChanged += (_, _) => { if (!_syncing && _vm != null && _schema.SelectedItem is string s && s != _vm.Schema) _vm.Schema = s; };
        if (UiKit.Style("TreeItem") is { } item) _available.ItemContainerStyle = item;
        _available.ItemTemplate = FuncTemplate.Create<DbObject>(o =>
        {
            var row = new Stack { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 10, 0) };
            row.Children.Add(new AppIcon { Kind = Icons.For(o?.Kind ?? ObjectKind.Table), Width = 15, Height = 15, Foreground = Icons.Tint(o?.Kind ?? ObjectKind.Table), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = o?.Name, VerticalAlignment = VerticalAlignment.Center });
            return row;
        });
        _available.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && _available.SelectedItem is DbObject o && (e.OriginalSource as DependencyObject).FindListBoxItem() != null)
                _ = _vm?.AddTableAsync(o);
        };
        _available.KeyDown += (_, e) => { if (e.Key == Key.Enter && _available.SelectedItem is DbObject o) { e.Handled = true; _ = _vm?.AddTableAsync(o); } };

        var leftTop = new Stack { Spacing = 6, Margin = new Thickness(8) };
        leftTop.Children.Add(_schema);
        leftTop.Children.Add(_search);
        leftTop.Children.Add(new TextBlock { Text = "Double-click a table to add it. Tables join along foreign keys automatically.", FontSize = 11.5, TextWrapping = TextWrapping.Wrap }.Styled("Faint"));
        var left = Ui.TopFill(leftTop, _available).Dyn(Panel.BackgroundProperty, "Bg1");

        static UIElement Section(string title, UIElement body, FrameworkElement? action = null)
        {
            var head = new DockPanel { Margin = new Thickness(0, 10, 0, 4) };
            if (action != null) head.Children.Add(action.Docked(Dock.Right));
            var t = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center }.Styled("Section");
            t.Margin = new Thickness(0);
            head.Children.Add(t);
            var sp = new StackPanel();
            sp.Children.Add(head);
            sp.Children.Add(body);
            return sp;
        }
        var distinct = new CheckBox { Content = "Distinct", VerticalAlignment = VerticalAlignment.Center };
        distinct.OnToggled(on => { if (_vm != null) { _vm.Model.Distinct = on; _vm.Changed(); } });
        var limit = new TextBox { Text = "1000", Width = 100, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Right }.Tip("Row limit (0 = no limit)");
        void CommitLimit()
        {
            if (_vm == null) return;
            var ok = int.TryParse((limit.Text ?? "").Trim(), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var n);
            n = ok ? Math.Clamp(n, 0, 10_000_000) : _vm.Model.Limit ?? 0;
            limit.Text = n.ToString(CultureInfo.CurrentCulture);
            _vm.Model.Limit = n > 0 ? n : null;
            _vm.Changed();
        }
        limit.LostFocus += (_, _) => CommitLimit();
        limit.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitLimit(); } };
        var any = new CheckBox { Content = "Match any filter (OR)", VerticalAlignment = VerticalAlignment.Center };
        any.OnToggled(on => { if (_vm != null) { _vm.Model.MatchAll = !on; _vm.Changed(); } });
        var options = new Stack { Orientation = Orientation.Horizontal, Spacing = 14 };
        options.Children.Add(distinct);
        options.Children.Add(any);
        options.Children.Add(new TextBlock { Text = "Limit", VerticalAlignment = VerticalAlignment.Center }.Styled("Dim"));
        options.Children.Add(limit);

        var design = new StackPanel { Margin = new Thickness(10, 0, 10, 10) };
        design.Children.Add(Section("Joins", _joins));
        design.Children.Add(Section("Columns", _columns));
        design.Children.Add(Section("Filters", _filters, Ui.Tool(IconKind.FilterPlusOutline, "Add filter", () => _vm?.AddFilter())));
        design.Children.Add(Section("Options", options));
        var centerBody = new StackPanel();
        centerBody.Children.Add(_tables);
        centerBody.Children.Add(design);
        var center = new ScrollViewer { Content = centerBody, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };

        var sqlBar = Ui.Toolbar(
            Ui.Tool(IconKind.Play, "Run", () => _vm?.OpenInQuery(true)),
            Ui.Tool(IconKind.FileDocumentEditOutline, "Open in query tab", () => _vm?.OpenInQuery(false)),
            Ui.Tool(IconKind.ContentCopy, "Copy SQL", () => { if (_vm != null) _ = Dialogs.CopyTextAsync(_vm.Sql); }));
        var sqlPane = Ui.TopFill(sqlBar, _sql);

        var main = Ui.Split(center, sqlPane, false, "*,Auto,220");
        var leftHost = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = left }.Dyn(Border.BorderBrushProperty, "BorderBrush");
        Content = Ui.Split(leftHost, main, true, "240,Auto,*");
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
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
        _syncing = true;
        try
        {
            _schema.ItemsSource = _vm.Schemas.Count > 0 ? _vm.Schemas : new List<string> { _vm.Schema };
            _schema.SelectedItem = _vm.Schema;
        }
        finally { _syncing = false; }
        var f = _search.Text ?? "";
        _available.ItemsSource = _vm.Available.Where(o => f.Length == 0 || o.Name.Contains(f, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static TextBlock Faint(string text, bool wrap = false) =>
        new TextBlock { Text = text, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap, VerticalAlignment = VerticalAlignment.Center }.Styled("Faint");

    private static Stack Row(params UIElement[] children)
    {
        var sp = new Stack { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var c in children) sp.Children.Add(c);
        return sp;
    }

    private void Rebuild()
    {
        var vm = _vm!;
        var m = vm.Model;
        _sql.Text = vm.Sql;

        _tables.Children.Clear();
        if (m.Tables.Count == 0)
        {
            var empty = Faint("Add tables from the list on the left to start.");
            empty.Margin = new Thickness(4, 8, 4, 8);
            _tables.Children.Add(empty);
        }
        foreach (var t in m.Tables)
        {
            var cols = new StackPanel();
            foreach (var c in t.Columns)
            {
                var col = c;
                var cb = new CheckBox { Content = new TextBlock { Text = c, FontSize = 12.5 }, IsChecked = m.Columns.Any(x => x.Table == t && x.Column == c), MinHeight = 22 };
                cb.OnToggled(on => vm.ToggleColumn(t, col, on));
                cols.Children.Add(cb);
            }
            var alias = new TextBox { Text = t.Alias, Width = 54, Padding = new Thickness(4, 1, 4, 1), MinHeight = 22, FontSize = 12, VerticalAlignment = VerticalAlignment.Center }.Tip("Alias");
            void CommitAlias()
            {
                var a = (alias.Text ?? "").Trim();
                if (a.Length > 0 && a != t.Alias && m.Tables.All(x => x == t || x.Alias != a)) { t.Alias = a; vm.Changed(true); }
                else alias.Text = t.Alias;
            }
            alias.LostFocus += (_, _) => CommitAlias();
            alias.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; CommitAlias(); } };
            var remove = Ui.Tool(IconKind.Close, null, () => vm.RemoveTable(t), "Remove table");
            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            head.Children.Add(remove.Docked(Dock.Right));
            head.Children.Add(alias.Docked(Dock.Right));
            head.Children.Add(new TextBlock { Text = t.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
            var card = Ui.Card(Ui.TopFill(head, new ScrollViewer { MaxHeight = 220, Content = cols, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false }), new Thickness(0, 0, 10, 10));
            card.Width = 220;
            card.Padding = new Thickness(10, 8, 10, 8);
            card.VerticalAlignment = VerticalAlignment.Top;
            _tables.Children.Add(card);
        }

        _joins.Children.Clear();
        if (m.Tables.Count > 1 && m.Joins.Count == 0)
            _joins.Children.Add(Faint("No foreign key links these tables: they are cross joined. Edit the SQL in a query tab to add a condition.", wrap: true));
        foreach (var j in m.Joins)
        {
            var join = j;
            var kind = new ComboBox { ItemsSource = QbJoin.Kinds, SelectedItem = j.Kind, MinWidth = 120 };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is string k) { join.Kind = k; vm.Changed(); } };
            _joins.Children.Add(Row(
                new TextBlock { Text = $"{j.Left.Name} ({j.Left.Alias})", VerticalAlignment = VerticalAlignment.Center },
                kind,
                new TextBlock { Text = $"{j.Right.Name} ({j.Right.Alias})", VerticalAlignment = VerticalAlignment.Center },
                Faint("ON " + j.Condition)));
        }

        _columns.Children.Clear();
        if (m.Columns.Count == 0)
            _columns.Children.Add(Faint("No columns picked: the query selects every column (*)."));
        foreach (var c in m.Columns)
        {
            var col = c;
            var agg = new ComboBox { ItemsSource = QbColumn.Aggregates, SelectedItem = c.Aggregate, Width = 140 };
            agg.ItemTemplate = FuncTemplate.Create<string>(s => new TextBlock { Text = string.IsNullOrEmpty(s) ? "(value)" : s });
            agg.SelectionChanged += (_, _) => { col.Aggregate = agg.SelectedItem as string ?? ""; vm.Changed(); };
            var alias = new TextBox { Text = c.Alias, Width = 120 }.Hint("alias");
            alias.TextChanged += (_, _) => { col.Alias = (alias.Text ?? "").Trim(); vm.Changed(); };
            var sort = new ComboBox { ItemsSource = QbColumn.Sorts, SelectedItem = c.Sort, Width = 100 };
            sort.ItemTemplate = FuncTemplate.Create<string>(s => new TextBlock { Text = string.IsNullOrEmpty(s) ? "(no sort)" : s });
            sort.SelectionChanged += (_, _) => { col.Sort = sort.SelectedItem as string ?? ""; vm.Changed(); };
            var output = new CheckBox { Content = "Show", IsChecked = c.Output, VerticalAlignment = VerticalAlignment.Center };
            output.OnToggled(on => { col.Output = on; vm.Changed(); });
            _columns.Children.Add(Row(
                new TextBlock { Text = $"{c.Table.Alias}.{c.Column}", Width = 200, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                agg, alias, sort, output, Ui.Tool(IconKind.Close, null, () => vm.RemoveColumn(col), "Remove")));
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
            var value = new TextBox { Text = f.Value, Width = 220, IsEnabled = !f.Operator.StartsWith("IS ") }.Hint("value");
            op.SelectionChanged += (_, _) => { flt.Operator = op.SelectedItem as string ?? "="; value.IsEnabled = !flt.Operator.StartsWith("IS "); vm.Changed(); };
            value.TextChanged += (_, _) => { flt.Value = value.Text ?? ""; vm.Changed(); };
            _filters.Children.Add(Row(colBox, op, value, Ui.Tool(IconKind.Close, null, () => vm.RemoveFilter(flt), "Remove filter")));
        }
    }
}

internal static class TreeExt
{
    /// <summary>The list item that contains this element, or null (e.g. a click on the scroll bar).</summary>
    public static ListBoxItem? FindListBoxItem(this DependencyObject? d)
    {
        while (d != null && d is not ListBoxItem) d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d);
        return d as ListBoxItem;
    }
}
