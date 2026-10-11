using DbMaster.App.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using DbMaster.App.Controls.Charts;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.Core.Admin;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Admin;

public sealed class MonitorView : UserControl
{
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly DataGridView _dbGrid = new() { ShowTypesInHeader = false };
    private readonly LineChart _tps = new() { Title = "Transactions / s" };
    private readonly LineChart _sessions = new() { Title = "Sessions" };
    private readonly LineChart _writes = new() { Title = "Rows written / s" };
    private readonly LineChart _reads = new() { Title = "Rows read / s" };
    private readonly StackPanel _pageTools = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private MonitorViewModel? _vm;

    public MonitorView()
    {
        Background = (IBrush?)Application.Current!.FindResource("Bg0");
        _tps.Series.Add(new ChartSeries { Name = "commit", Slot = 0 });
        _tps.Series.Add(new ChartSeries { Name = "rollback", Slot = 1 });
        _sessions.Series.Add(new ChartSeries { Name = "active", Slot = 0 });
        _sessions.Series.Add(new ChartSeries { Name = "idle", Slot = 2 });
        _sessions.Series.Add(new ChartSeries { Name = "idle in tx", Slot = 1 });
        _writes.Series.Add(new ChartSeries { Name = "insert", Slot = 0 });
        _writes.Series.Add(new ChartSeries { Name = "update", Slot = 1 });
        _writes.Series.Add(new ChartSeries { Name = "delete", Slot = 2 });
        _reads.Series.Add(new ChartSeries { Name = "rows read", Slot = 0 });
        _sessions.Format = v => v.ToString("0");

        // left navigation
        var nav = new ListBox { Classes = { "flat", "tree" }, Width = 210, [!ItemsControl.ItemsSourceProperty] = new Binding("Pages"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("SelectedPage") };
        nav.ItemTemplate = new FuncDataTemplate<MonitorPage>((p, _) => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(12, 0),
            Children = { new AppIcon { Kind = p?.Icon ?? MaterialIconKind.Circle, Width = 15, Height = 15 }, new TextBlock { Text = p?.Title, VerticalAlignment = VerticalAlignment.Center, FontSize = 12.5 } },
        });
        var navBox = new Border { Background = (IBrush?)Application.Current!.FindResource("Bg1"), BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = new DockPanel { Children = { nav } } };

        // header toolbar
        var auto = new ToggleButton { Classes = { "tool" }, [!ToggleButton.IsCheckedProperty] = new Binding("AutoRefresh"), Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new AppIcon { Kind = MaterialIconKind.Sync }, new TextBlock { Text = "Live" } } } };
        var interval = new ComboBox { [!ItemsControl.ItemsSourceProperty] = new Binding("Intervals"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Interval"), MinWidth = 70 };
        interval.ItemTemplate = new FuncDataTemplate<int>((i, _) => new TextBlock { Text = $"{i}s" });
        var refresh = new Button { Classes = { "tool" }, Content = new AppIcon { Kind = MaterialIconKind.Refresh }, [!Button.CommandProperty] = new Binding("RefreshPageCommand") };
        var filter = new TextBox { Classes = { "search" }, Width = 220, PlaceholderText = "Filter rows", [!TextBox.TextProperty] = new Binding("QuickFilter"), [!IsVisibleProperty] = new Binding("IsGridPage") };
        var title = new TextBlock { Classes = { "h2" }, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.TextProperty] = new Binding("SelectedPage.Title") };
        var status = new TextBlock { Classes = { "faint" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.TextProperty] = new Binding("PageStatus"), [!IsVisibleProperty] = new Binding("IsGridPage") };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto"), Margin = new Thickness(14, 8) };
        header.Children.Add(title);
        _pageTools.Margin = new Thickness(16, 0, 0, 0);
        Grid.SetColumn(_pageTools, 1);
        header.Children.Add(_pageTools);
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { status, filter, auto, interval, refresh } };
        Grid.SetColumn(right, 3);
        header.Children.Add(right);

        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 14, 8), [!TextBlock.TextProperty] = new Binding("PageError"), [!IsVisibleProperty] = new Binding("PageError") { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };

        // dashboard
        var tiles = new ItemsControl { [!ItemsControl.ItemsSourceProperty] = new Binding("Tiles") };
        tiles.ItemsPanel = new FuncTemplate<Panel?>(() => new UniformGrid { Columns = 4 });
        tiles.ItemTemplate = new FuncDataTemplate<KpiTile>((t, _) =>
        {
            var value = new TextBlock { FontSize = 22, FontWeight = FontWeight.SemiBold, [!TextBlock.TextProperty] = new Binding("Value") };
            var warnIcon = new AppIcon { Kind = MaterialIconKind.AlertCircleOutline, Foreground = Icons.Brush("#F5B547"), Width = 16, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, [!IsVisibleProperty] = new Binding("Warn") };
            return new Border
            {
                Classes = { "card" }, Margin = new Thickness(5), Padding = new Thickness(14, 10),
                Child = new StackPanel { Spacing = 2, Children =
                {
                    new TextBlock { Text = t?.Title, Classes = { "dim" }, FontSize = 12 },
                    new StackPanel { Orientation = Orientation.Horizontal, Children = { value, warnIcon } },
                    new TextBlock { Classes = { "faint" }, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, [!TextBlock.TextProperty] = new Binding("Sub") },
                } },
            };
        });
        var charts = new UniformGrid { Columns = 2, Margin = new Thickness(0, 4) };
        foreach (var c in new Control[] { _tps, _sessions, _writes, _reads }) { c.Margin = new Thickness(5); c.Height = 210; charts.Children.Add(c); }
        var dbTitle = new TextBlock { Text = "DATABASES", Classes = { "section" }, Margin = new Thickness(6, 8, 0, 4) };
        _dbGrid.Height = 220;
        _dbGrid[!DataGridView.SourceProperty] = new Binding("Databases");
        var dashboard = new ScrollViewer
        {
            Padding = new Thickness(9, 0, 9, 12),
            Content = new StackPanel { Children = { tiles, charts, dbTitle, new Border { Classes = { "card" }, Padding = new Thickness(0), ClipToBounds = true, Margin = new Thickness(5, 0), Child = _dbGrid } } },
            [!IsVisibleProperty] = new Binding("IsDashboard"),
        };

        // grid pages
        _grid[!DataGridView.SourceProperty] = new Binding("PageSource");
        var gridBox = new Border { BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = _grid, [!IsVisibleProperty] = new Binding("IsGridPage") };
        var statementsMissing = new StackPanel
        {
            Margin = new Thickness(20), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, [!IsVisibleProperty] = new Binding("StatementsMissing"),
            Children =
            {
                new TextBlock { Text = "pg_stat_statements is not installed in this database.", Classes = { "h2" } },
                new TextBlock { Text = "It records execution statistics of every statement. Add it to shared_preload_libraries, restart the server, then create the extension.", TextWrapping = TextWrapping.Wrap, MaxWidth = 640, Classes = { "dim" } },
                new Button { Content = new TextBlock { Text = "CREATE EXTENSION pg_stat_statements", Foreground = Brushes.White }, Classes = { "primary" }, [!Button.CommandProperty] = new Binding("CreateStatementsExtensionCommand") },
            },
        };

        // logs
        var logFiles = new ComboBox { MinWidth = 300, [!ItemsControl.ItemsSourceProperty] = new Binding("LogFiles"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("LogFile") };
        var logText = new TextBox { IsReadOnly = true, AcceptsReturn = true, Classes = { "mono" }, FontSize = 12, TextWrapping = TextWrapping.NoWrap, [!TextBox.TextProperty] = new Binding("LogText") };
        var logs = new DockPanel { Margin = new Thickness(14, 0, 14, 14), [!IsVisibleProperty] = new Binding("IsLogs") };
        var logBar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 8), Children = { logFiles, new Button { Content = "Reload", [!Button.CommandProperty] = new Binding("LoadLogCommand") } } };
        DockPanel.SetDock(logBar, Dock.Top);
        logs.Children.Add(logBar);
        logs.Children.Add(logText);

        var body = new Panel { Children = { dashboard, gridBox, statementsMissing, logs } };
        var main = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(error, Dock.Top);
        main.Children.Add(header);
        main.Children.Add(error);
        main.Children.Add(body);
        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        root.Children.Add(navBox);
        Grid.SetColumn(main, 1);
        root.Children.Add(main);
        Content = root;

        _grid.CellDoubleClicked += (_, e) => OnRowAction(e.Row);
        _grid.ContextMenuBuilding += (_, e) => BuildMenu(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) { _vm.Sampled -= OnSampled; _vm.PropertyChanged -= OnVmPropertyChanged; }
        _vm = DataContext as MonitorViewModel;
        if (_vm == null) return;
        _vm.Sampled += OnSampled;
        _vm.PropertyChanged += OnVmPropertyChanged;
        foreach (var c in new[] { _tps, _sessions, _writes, _reads }) c.SampleSeconds = _vm.Interval;
        BuildPageTools();
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs p)
    {
        if (sender != _vm || _vm == null) return;
        if (p.PropertyName is nameof(MonitorViewModel.SelectedPage)) BuildPageTools();
        if (p.PropertyName is nameof(MonitorViewModel.Interval)) foreach (var c in new[] { _tps, _sessions, _writes, _reads }) { c.SampleSeconds = _vm.Interval; c.Clear(); }
    }

    private void OnSampled(ServerSample p, ServerSample c, double dt)
    {
        double r(long a, long b) => Math.Max(0, (b - a) / dt);
        _tps.Push(r(p.XactCommit, c.XactCommit), r(p.XactRollback, c.XactRollback));
        _sessions.Push(c.Active, c.Idle, c.IdleInTx);
        _writes.Push(r(p.TupInserted, c.TupInserted), r(p.TupUpdated, c.TupUpdated), r(p.TupDeleted, c.TupDeleted));
        _reads.Push(r(p.TupReturned + p.TupFetched, c.TupReturned + c.TupFetched));
    }

    private Button Tool(MaterialIconKind icon, string text, Action a, bool danger = false)
    {
        var mi = new AppIcon { Kind = icon };
        if (danger) mi.Foreground = Icons.Brush("#F26B6B");
        var b = new Button { Classes = { "tool" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { mi, new TextBlock { Text = text } } } };
        b.Click += (_, _) => a();
        return b;
    }

    private IEnumerable<int> SelectedRows() => _grid.SelectedRows();

    private IEnumerable<string> SelectedTables(string schemaCol, string tableCol) =>
        SelectedRows().Select(r => (_vm!.CellOf(r, schemaCol), _vm.CellOf(r, tableCol))).Where(x => x.Item1 != null && x.Item2 != null)
            .Select(x => DbMaster.Core.Sql.Ident.Qualified(x.Item1!, x.Item2!)).Distinct();

    private void BuildPageTools()
    {
        _pageTools.Children.Clear();
        if (_vm == null) return;
        switch (_vm.Page)
        {
            case "activity":
                _pageTools.Children.Add(new CheckBox { Content = "Show idle", [!ToggleButton.IsCheckedProperty] = new Binding("ShowIdle") });
                _pageTools.Children.Add(new CheckBox { Content = "Background processes", [!ToggleButton.IsCheckedProperty] = new Binding("ShowSystem") });
                _pageTools.Children.Add(Tool(MaterialIconKind.StopCircleOutline, "Cancel query", () => ForPids(pid => _vm.CancelAsync(pid, false))));
                _pageTools.Children.Add(Tool(MaterialIconKind.CloseCircle, "Terminate", () => ForPids(pid => _vm.CancelAsync(pid, true)), danger: true));
                _pageTools.Children.Add(Tool(MaterialIconKind.CodeTags, "Open query", () => OpenQuery("query")));
                break;
            case "locks":
                _pageTools.Children.Add(Tool(MaterialIconKind.CloseCircle, "Terminate blocking session", () => { foreach (var r in SelectedRows()) if (int.TryParse(_vm.CellOf(r, "blocking_pid"), out var pid)) _ = _vm.CancelAsync(pid, true); }, danger: true));
                break;
            case "statements":
                var order = new ComboBox { [!ItemsControl.ItemsSourceProperty] = new Binding("StatementOrders"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("StatementsOrder"), MinWidth = 100 };
                _pageTools.Children.Add(new TextBlock { Text = "Order by", VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } });
                _pageTools.Children.Add(order);
                _pageTools.Children.Add(Tool(MaterialIconKind.CodeTags, "Open query", () => OpenQuery("query")));
                _pageTools.Children.Add(Tool(MaterialIconKind.Broom, "Reset", () => _vm.ResetStatementsCommand.Execute(null)));
                break;
            case "tables":
                _pageTools.Children.Add(Tool(MaterialIconKind.Broom, "Vacuum", () => _ = _vm.MaintenanceAsync(SelectedTables("schema", "table"), "VACUUM")));
                _pageTools.Children.Add(Tool(MaterialIconKind.ChartBar, "Analyze", () => _ = _vm.MaintenanceAsync(SelectedTables("schema", "table"), "ANALYZE")));
                _pageTools.Children.Add(Tool(MaterialIconKind.SortAscending, "Reindex", () => _ = _vm.MaintenanceAsync(SelectedTables("schema", "table"), "REINDEX")));
                break;
            case "indexes":
                _pageTools.Children.Add(Tool(MaterialIconKind.SortAscending, "Reindex", () =>
                    _ = MaintenanceForm.ShowAsync(_vm.Main, _vm.Target, SelectedTables("schema", "index").ToList(), "REINDEX", "INDEX")));
                _pageTools.Children.Add(Tool(MaterialIconKind.DeleteOutline, "Drop index", async () =>
                {
                    var idx = SelectedTables("schema", "index").ToList();
                    if (idx.Count == 0) return;
                    var sql = string.Join("\n", idx.Select(i => $"DROP INDEX CONCURRENTLY IF EXISTS {i};"));
                    var edited = await Dialogs.SqlPreviewAsync("Drop indexes", sql, "Drop", danger: true, note: "Unused and duplicate indexes cost write time and space. Each is dropped CONCURRENTLY (no table lock).");
                    if (edited == null) return;
                    try
                    {
                        var r = await DbMaster.Core.Ddl.DdlExecutor.ExecuteAsync(_vm.Target.Server, _vm.Target.Database, edited);
                        if (!r.Success) await Dialogs.ErrorAsync("Drop index", r.Error ?? "");
                        await _vm.RefreshPageAsync();
                    }
                    catch (Exception ex) { await Dialogs.ErrorAsync("Drop index", ex.Message); }
                }, danger: true));
                break;
            case "settings":
                _pageTools.Children.Add(Tool(MaterialIconKind.Pencil, "Change…", () => { if (_grid.CurrentRow >= 0) _ = _vm.EditSettingAsync(_grid.CurrentRow); }));
                _pageTools.Children.Add(Tool(MaterialIconKind.Refresh, "Reload config", async () =>
                {
                    try { await _vm.Admin.ReloadConfigAsync(); Dialogs.Notify("Configuration reloaded", NotifyLevel.Success); await _vm.RefreshPageAsync(); }
                    catch (Exception ex) { await Dialogs.ErrorAsync("Reload config", ex.Message); }
                }));
                break;
            case "privileges":
                _pageTools.Children.Add(new ComboBox { MinWidth = 160, [!ItemsControl.ItemsSourceProperty] = new Binding("Roles"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("PrivilegeRole") });
                _pageTools.Children.Add(new TextBlock { Text = "in schema", VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } });
                _pageTools.Children.Add(new ComboBox { MinWidth = 140, [!ItemsControl.ItemsSourceProperty] = new Binding("Schemas"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("PrivilegeSchema") });
                break;
            case "replication":
                _pageTools.Children.Add(new ComboBox { MinWidth = 140, [!ItemsControl.ItemsSourceProperty] = new Binding("ReplicationViews"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("ReplicationView") });
                break;
        }
    }

    private void ForPids(Func<int, Task> action)
    {
        foreach (var r in SelectedRows().ToList())
            if (int.TryParse(_vm!.CellOf(r, "pid"), out var pid)) _ = action(pid);
    }

    private void OpenQuery(string column)
    {
        var q = _vm?.CellOf(_grid.CurrentRow, column);
        if (q != null) _vm!.Main.OpenQuery(_vm.Target.Profile, _vm.Target.Database, q);
    }

    private void OnRowAction(int row)
    {
        if (_vm == null) return;
        switch (_vm.Page)
        {
            case "settings": _ = _vm.EditSettingAsync(row); break;
            case "activity" or "statements": OpenQuery("query"); break;
            case "tables":
                var schema = _vm.CellOf(row, "schema"); var table = _vm.CellOf(row, "table");
                if (schema != null && table != null) _ = OpenTableAsync(schema, table);
                break;
        }
    }

    private async Task OpenTableAsync(string schema, string table)
    {
        var rel = await new DbMaster.Core.Catalog.CatalogService(_vm!.Target.Server, _vm.Target.Database).ResolveRelationAsync(schema, table);
        if (rel != null) await _vm.Main.OpenTableAsync(_vm.Target, rel);
    }

    private void BuildMenu(GridContextEventArgs e)
    {
        if (_vm == null || e.Row < 0) return;
        if (_vm.Page == "activity" && int.TryParse(_vm.CellOf(e.Row, "pid"), out var pid))
        {
            var cancel = new MenuItem { Header = $"Cancel query {pid}" };
            cancel.Click += (_, _) => _ = _vm.CancelAsync(pid, false);
            var term = new MenuItem { Header = $"Terminate session {pid}", Foreground = Icons.Brush("#F26B6B") };
            term.Click += (_, _) => _ = _vm.CancelAsync(pid, true);
            e.Menu.Items.Insert(0, cancel);
            e.Menu.Items.Insert(1, term);
            e.Menu.Items.Insert(2, new Separator());
        }
    }
}
