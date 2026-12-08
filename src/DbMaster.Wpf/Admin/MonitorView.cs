using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using DbMaster.Core.Admin;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Charts;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Admin;

public sealed class MonitorView : UserControl
{
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly DataGridView _dbGrid = new() { ShowTypesInHeader = false };
    private readonly LineChart _tps = new() { Title = "Transactions / s" };
    private readonly LineChart _sessions = new() { Title = "Sessions" };
    private readonly LineChart _writes = new() { Title = "Rows written / s" };
    private readonly LineChart _reads = new() { Title = "Rows read / s" };
    private readonly Stack _pageTools = new() { Orientation = Orientation.Horizontal, Spacing = 4, Margin = new Thickness(16, 0, 0, 0) };
    private readonly ListBox _nav = new ListBox { Width = 200, Margin = new Thickness(0, 6, 0, 0) }.Styled("FlatList");
    private readonly ComboBox _interval = new ComboBox { MinWidth = 64, ItemStringFormat = "{0}s", VerticalAlignment = VerticalAlignment.Center }.Tip("Refresh interval");
    private readonly ComboBox _logFiles = new() { MinWidth = 300 };
    private MonitorViewModel? _vm;
    private bool _attached;

    private LineChart[] Charts => new[] { _tps, _sessions, _writes, _reads };

    public MonitorView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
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
        // items and selection are set from code: a bound ListBox / ComboBox can push null into the view model when it
        // leaves the visual tree (its ItemsSource binding may clear before its SelectedItem binding detaches)
        var nav = _nav;
        nav.ItemContainerStyle = UiKit.Style("TreeItem");
        nav.SelectionChanged += (_, _) => { if (_vm != null && nav.SelectedItem is MonitorPage p && p != _vm.SelectedPage) _vm.SelectedPage = p; };
        nav.ItemTemplate = CodeTemplate.For<MonitorPage>(p => new Stack
        {
            Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 0, 10, 0),
            Children = { new AppIcon { Kind = p.Icon, Width = 15, Height = 15 }, UiKit.Text(p.Title) },
        });
        System.Windows.Automation.AutomationProperties.SetName(nav, "Monitor pages");
        var navBox = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = nav }
            .Dyn(Border.BackgroundProperty, "Bg1").Dyn(Border.BorderBrushProperty, "BorderBrush");

        // header toolbar
        var auto = new ToggleButton
        {
            Content = new Stack { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new AppIcon { Kind = IconKind.Sync, Width = 16, Height = 16 }, UiKit.Text("Live") } },
        }.Styled("ToolToggle").Tip("Refresh automatically");
        auto.SetBinding(ToggleButton.IsCheckedProperty, new Binding("AutoRefresh") { Mode = BindingMode.TwoWay });
        var interval = _interval;
        interval.SetBinding(Selector.SelectedItemProperty, new Binding("Interval") { Mode = BindingMode.TwoWay });
        var refresh = new Button { Content = new AppIcon { Kind = IconKind.Refresh, Width = 16, Height = 16 } }.Styled("ToolButton").Tip("Refresh");
        refresh.SetBinding(ButtonBase.CommandProperty, new Binding("RefreshPageCommand"));
        var filter = new TextBox { Width = 200, VerticalAlignment = VerticalAlignment.Center }.Hint("Filter rows");
        filter.SetBinding(TextBox.TextProperty, new Binding("QuickFilter") { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        filter.SetBinding(VisibilityProperty, new Binding("IsGridPage") { Converter = Converters.Visible });
        System.Windows.Automation.AutomationProperties.SetName(filter, "Filter rows");
        var title = UiKit.Text(null, "H2");
        title.SetBinding(TextBlock.TextProperty, new Binding("SelectedPage.Title"));
        var status = UiKit.Text(null, "Faint", 12);
        status.SetBinding(TextBlock.TextProperty, new Binding("PageStatus"));
        status.SetBinding(VisibilityProperty, new Binding("IsGridPage") { Converter = Converters.Visible });
        var header = new Grid { Margin = new Thickness(10, 5, 10, 5) }.Cols("Auto,Auto,*,Auto");
        header.Children.Add(title.At(0, 0));
        _pageTools.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_pageTools.At(0, 1));
        var right = new Stack { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { status, filter, auto, interval, refresh } };
        header.Children.Add(right.At(0, 3));

        var error = UiKit.SelectableText(null);
        error.Margin = new Thickness(10, 0, 10, 6);
        error.SetResourceReference(ForegroundProperty, "Danger");
        error.SetBinding(TextBox.TextProperty, new Binding("PageError") { Mode = BindingMode.OneWay });
        error.SetBinding(VisibilityProperty, new Binding("PageError") { Converter = Converters.VisibleIfSet });

        // dashboard
        var tiles = new ItemsControl { Focusable = false, ItemsPanel = CodeTemplate.Panel<UniformGrid>((UniformGrid.ColumnsProperty, 4)) };
        tiles.SetBinding(ItemsControl.ItemsSourceProperty, new Binding("Tiles"));
        tiles.ItemTemplate = CodeTemplate.For<KpiTile>(t =>
        {
            var value = new TextBlock { FontSize = 20, FontWeight = FontWeights.SemiBold };
            value.SetBinding(TextBlock.TextProperty, new Binding("Value"));
            var warnIcon = new AppIcon { Kind = IconKind.AlertCircleOutline, Width = 16, Height = 16, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            warnIcon.SetResourceReference(AppIcon.ForegroundProperty, "Warning");
            warnIcon.SetBinding(VisibilityProperty, new Binding("Warn") { Converter = Converters.Visible });
            var sub = new TextBlock { FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis }.Styled("Faint");
            sub.SetBinding(TextBlock.TextProperty, new Binding("Sub"));
            sub.SetBinding(ToolTipProperty, new Binding("Sub"));
            return new Border
            {
                Margin = new Thickness(4), Padding = new Thickness(10, 5, 10, 6),
                Child = new Stack
                {
                    Spacing = 1,
                    Children =
                    {
                        UiKit.Text(t.Title, "Dim", 12),
                        new StackPanel { Orientation = Orientation.Horizontal, Children = { value, warnIcon } },
                        sub,
                    },
                },
            }.Styled("Card");
        });
        var charts = new UniformGrid { Columns = 2, Margin = new Thickness(0, 2, 0, 2) };
        foreach (var c in Charts) { c.Margin = new Thickness(4); c.Height = 200; charts.Children.Add(c); }
        var dbTitle = UiKit.Text("DATABASES", "Section");
        dbTitle.Margin = new Thickness(6, 8, 0, 4);
        _dbGrid.Height = 220;
        var dbCard = new Border { Padding = new Thickness(0), ClipToBounds = true, Margin = new Thickness(4, 0, 4, 0), Child = _dbGrid }.Styled("Card");
        var dashboard = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            Content = new StackPanel { Margin = new Thickness(6, 0, 6, 12), Children = { tiles, charts, dbTitle, dbCard } },
        };
        dashboard.SetBinding(VisibilityProperty, new Binding("IsDashboard") { Converter = Converters.Visible });

        // grid pages
        var gridBox = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _grid }.Dyn(Border.BorderBrushProperty, "BorderBrush");
        gridBox.SetBinding(VisibilityProperty, new Binding("IsGridPage") { Converter = Converters.Visible });
        var createExt = new Button { Content = "CREATE EXTENSION pg_stat_statements", HorizontalAlignment = HorizontalAlignment.Left }.Styled("PrimaryButton");
        createExt.SetBinding(ButtonBase.CommandProperty, new Binding("CreateStatementsExtensionCommand"));
        var statementsMissing = new Stack
        {
            Margin = new Thickness(20), Spacing = 10, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            Children =
            {
                UiKit.Text("pg_stat_statements is not installed in this database.", "H2"),
                new TextBlock { Text = "It records execution statistics of every statement. Add it to shared_preload_libraries, restart the server, then create the extension.", TextWrapping = TextWrapping.Wrap, MaxWidth = 640 }.Styled("Dim"),
                createExt,
            },
        };
        // covers the (empty) grid while the extension is missing
        var statementsBox = new Border { Child = statementsMissing }.Dyn(Border.BackgroundProperty, "Bg0");
        statementsBox.SetBinding(VisibilityProperty, new Binding("StatementsMissing") { Converter = Converters.Visible });

        // logs
        var logFiles = _logFiles;
        logFiles.SetBinding(Selector.SelectedItemProperty, new Binding("LogFile") { Mode = BindingMode.TwoWay });
        System.Windows.Automation.AutomationProperties.SetName(logFiles, "Log file");
        var reload = new Button { Content = "Reload" };
        reload.SetBinding(ButtonBase.CommandProperty, new Binding("LoadLogCommand"));
        var logText = new TextBox
        {
            IsReadOnly = true, AcceptsReturn = true, FontSize = 12, TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
        };
        logText.SetResourceReference(FontFamilyProperty, "MonoFont");
        logText.SetBinding(TextBox.TextProperty, new Binding("LogText") { Mode = BindingMode.OneWay });
        var logBar = new Stack { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 0, 8), Children = { logFiles, reload } }.Docked(Dock.Top);
        var logs = new DockPanel { Margin = new Thickness(10, 0, 10, 10), Children = { logBar, logText } };
        logs.SetBinding(VisibilityProperty, new Binding("IsLogs") { Converter = Converters.Visible });

        var body = new Grid { Children = { dashboard, gridBox, statementsBox, logs } };
        var main = new DockPanel { Children = { header.Docked(Dock.Top), error.Docked(Dock.Top), body } };
        var root = new Grid().Cols("Auto,*");
        root.Children.Add(navBox.At(0, 0));
        root.Children.Add(main.At(0, 1));
        Content = root;

        _grid.CellDoubleClicked += (_, e) => OnRowAction(e.Row);
        _grid.ContextMenuBuilding += (_, e) => BuildMenu(e);

        DataContextChanged += (_, _) => { Detach(); if (IsLoaded) Attach(); };
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    // The view model outlives its views (tabs can rebuild them), so the view listens only while it is in the window.
    private void Attach()
    {
        if (_attached) return;
        _vm = DataContext as MonitorViewModel;
        if (_vm == null) return;
        _attached = true;
        _vm.Sampled += OnSampled;
        _vm.PropertyChanged += OnVmPropertyChanged;
        foreach (var c in Charts) c.SampleSeconds = _vm.Interval;
        if (_nav.ItemsSource != _vm.Pages) _nav.ItemsSource = _vm.Pages;
        _nav.SelectedItem = _vm.SelectedPage;
        if (_interval.ItemsSource != _vm.Intervals) _interval.ItemsSource = _vm.Intervals;
        if (_logFiles.ItemsSource != _vm.LogFiles) _logFiles.ItemsSource = _vm.LogFiles;
        _grid.Source = _vm.PageSource;
        _dbGrid.Source = _vm.Databases;
        BuildPageTools();
    }

    private void Detach()
    {
        if (_vm != null && _attached)
        {
            _vm.Sampled -= OnSampled;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _attached = false;
        _vm = null;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs p)
    {
        if (sender != _vm || _vm == null) return;
        switch (p.PropertyName)
        {
            case nameof(MonitorViewModel.SelectedPage):
                if (!Equals(_nav.SelectedItem, _vm.SelectedPage)) _nav.SelectedItem = _vm.SelectedPage;
                BuildPageTools();
                break;
            case nameof(MonitorViewModel.PageSource): _grid.Source = _vm.PageSource; break;
            case nameof(MonitorViewModel.Databases): _dbGrid.Source = _vm.Databases; break;
            case nameof(MonitorViewModel.Interval):
                foreach (var c in Charts) { c.SampleSeconds = _vm.Interval; c.Clear(); }
                break;
        }
    }

    private void OnSampled(ServerSample p, ServerSample c, double dt)
    {
        double r(long a, long b) => Math.Max(0, (b - a) / dt);
        _tps.Push(r(p.XactCommit, c.XactCommit), r(p.XactRollback, c.XactRollback));
        _sessions.Push(c.Active, c.Idle, c.IdleInTx);
        _writes.Push(r(p.TupInserted, c.TupInserted), r(p.TupUpdated, c.TupUpdated), r(p.TupDeleted, c.TupDeleted));
        _reads.Push(r(p.TupReturned + p.TupFetched, c.TupReturned + c.TupFetched));
    }

    private static Button Tool(IconKind icon, string text, Action a, bool danger = false)
    {
        var mi = new AppIcon { Kind = icon, Width = 16, Height = 16 };
        if (danger) mi.SetResourceReference(AppIcon.ForegroundProperty, "Danger");
        var b = new Button { Content = new Stack { Orientation = Orientation.Horizontal, Spacing = 5, Children = { mi, UiKit.Text(text) } } }.Styled("ToolButton");
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += (_, _) => a();
        return b;
    }

    private static TextBlock Label(string text) => UiKit.Text(text, "Dim");

    private static ComboBox Combo(System.Collections.IEnumerable items, string selected, double minWidth)
    {
        var c = new ComboBox { MinWidth = minWidth, VerticalAlignment = VerticalAlignment.Center, ItemsSource = items };
        c.SetBinding(Selector.SelectedItemProperty, new Binding(selected) { Mode = BindingMode.TwoWay });
        return c;
    }

    private static CheckBox Check(string text, string path)
    {
        var c = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        c.SetBinding(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        return c;
    }

    private IEnumerable<int> SelectedRows() => _grid.SelectedRows();

    private IEnumerable<string> SelectedTables(string schemaCol, string tableCol) =>
        SelectedRows().Select(r => (_vm!.CellOf(r, schemaCol), _vm.CellOf(r, tableCol))).Where(x => x.Item1 != null && x.Item2 != null)
            .Select(x => DbMaster.Core.Sql.Ident.Qualified(x.Item1!, x.Item2!)).Distinct();

    private void BuildPageTools()
    {
        _pageTools.Children.Clear();
        var vm = _vm;
        if (vm == null) return;
        switch (vm.Page)
        {
            case "activity":
                _pageTools.Children.Add(Check("Show idle", "ShowIdle"));
                _pageTools.Children.Add(Check("Background processes", "ShowSystem"));
                _pageTools.Children.Add(Tool(IconKind.StopCircleOutline, "Cancel query", () => ForPids(pid => vm.CancelAsync(pid, false))));
                _pageTools.Children.Add(Tool(IconKind.CloseCircle, "Terminate", () => ForPids(pid => vm.CancelAsync(pid, true)), danger: true));
                _pageTools.Children.Add(Tool(IconKind.CodeTags, "Open query", () => OpenQuery("query")));
                break;
            case "locks":
                _pageTools.Children.Add(Tool(IconKind.CloseCircle, "Terminate blocking session", () =>
                {
                    foreach (var r in SelectedRows().ToList()) if (int.TryParse(vm.CellOf(r, "blocking_pid"), out var pid)) _ = vm.CancelAsync(pid, true);
                }, danger: true));
                break;
            case "statements":
                _pageTools.Children.Add(Label("Order by"));
                _pageTools.Children.Add(Combo(vm.StatementOrders, "StatementsOrder", 90));
                _pageTools.Children.Add(Tool(IconKind.CodeTags, "Open query", () => OpenQuery("query")));
                _pageTools.Children.Add(Tool(IconKind.Broom, "Reset", () => vm.ResetStatementsCommand.Execute(null)));
                break;
            case "tables":
                _pageTools.Children.Add(Tool(IconKind.Broom, "Vacuum", () => _ = vm.MaintenanceAsync(SelectedTables("schema", "table"), "VACUUM")));
                _pageTools.Children.Add(Tool(IconKind.ChartBar, "Analyze", () => _ = vm.MaintenanceAsync(SelectedTables("schema", "table"), "ANALYZE")));
                _pageTools.Children.Add(Tool(IconKind.SortAscending, "Reindex", () => _ = vm.MaintenanceAsync(SelectedTables("schema", "table"), "REINDEX")));
                break;
            case "indexes":
                _pageTools.Children.Add(Tool(IconKind.SortAscending, "Reindex", () =>
                    _ = MaintenanceForm.ShowAsync(vm.Main, vm.Target, SelectedTables("schema", "index").ToList(), "REINDEX", "INDEX")));
                _pageTools.Children.Add(Tool(IconKind.DeleteOutline, "Drop index", () => _ = DropIndexesAsync(vm), danger: true));
                break;
            case "settings":
                _pageTools.Children.Add(Tool(IconKind.Pencil, "Change…", () => { if (_grid.CurrentRow >= 0) _ = vm.EditSettingAsync(_grid.CurrentRow); }));
                _pageTools.Children.Add(Tool(IconKind.Refresh, "Reload config", () => _ = ReloadConfigAsync(vm)));
                break;
            case "privileges":
                _pageTools.Children.Add(Combo(vm.Roles, "PrivilegeRole", 160));
                _pageTools.Children.Add(Label("in schema"));
                _pageTools.Children.Add(Combo(vm.Schemas, "PrivilegeSchema", 140));
                break;
            case "replication":
                _pageTools.Children.Add(Combo(vm.ReplicationViews, "ReplicationView", 140));
                break;
        }
    }

    private async Task DropIndexesAsync(MonitorViewModel vm)
    {
        var idx = SelectedTables("schema", "index").ToList();
        if (idx.Count == 0) return;
        var sql = string.Join("\n", idx.Select(i => $"DROP INDEX CONCURRENTLY IF EXISTS {i};"));
        var edited = await Dialogs.SqlPreviewAsync("Drop indexes", sql, "Drop", danger: true, note: "Unused and duplicate indexes cost write time and space. Each is dropped CONCURRENTLY (no table lock).");
        if (edited == null) return;
        try
        {
            var r = await DbMaster.Core.Ddl.DdlExecutor.ExecuteAsync(vm.Target.Server, vm.Target.Database, edited);
            if (!r.Success) await Dialogs.ErrorAsync("Drop index", r.Error ?? "");
            await vm.RefreshPageAsync();
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Drop index", ex.Message); }
    }

    private static async Task ReloadConfigAsync(MonitorViewModel vm)
    {
        try { await vm.Admin.ReloadConfigAsync(); Dialogs.Notify("Configuration reloaded", NotifyLevel.Success); await vm.RefreshPageAsync(); }
        catch (Exception ex) { await Dialogs.ErrorAsync("Reload config", ex.Message); }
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
                var schema = _vm.CellOf(row, "schema");
                var table = _vm.CellOf(row, "table");
                if (schema != null && table != null) _ = OpenTableAsync(_vm, schema, table);
                break;
        }
    }

    private static async Task OpenTableAsync(MonitorViewModel vm, string schema, string table)
    {
        try
        {
            var rel = await new DbMaster.Core.Catalog.CatalogService(vm.Target.Server, vm.Target.Database).ResolveRelationAsync(schema, table);
            if (rel != null) await vm.Main.OpenTableAsync(vm.Target, rel);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Open table", ex.Message); }
    }

    private void BuildMenu(GridContextEventArgs e)
    {
        var vm = _vm;
        if (vm == null || e.Row < 0) return;
        if (vm.Page == "activity" && int.TryParse(vm.CellOf(e.Row, "pid"), out var pid))
        {
            var cancel = new MenuItem { Header = $"Cancel query {pid}", Icon = new AppIcon { Kind = IconKind.StopCircleOutline, Width = 16, Height = 16 } };
            cancel.Click += (_, _) => _ = vm.CancelAsync(pid, false);
            var term = new MenuItem { Header = $"Terminate session {pid}", Icon = new AppIcon { Kind = IconKind.CloseCircle, Width = 16, Height = 16 } };
            term.SetResourceReference(ForegroundProperty, "Danger");
            term.Click += (_, _) => _ = vm.CancelAsync(pid, true);
            e.Menu.Items.Insert(0, cancel);
            e.Menu.Items.Insert(1, term);
            e.Menu.Items.Insert(2, new Separator());
        }
    }
}
