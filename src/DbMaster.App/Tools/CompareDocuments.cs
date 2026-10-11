using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Controls;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Analysis;
using DbMaster.Core.Query;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Tools;

// ====================================================================== schema compare

public sealed partial class DiffItemVm(SchemaDifference d) : ObservableObject
{
    public SchemaDifference Diff => d;
    public string Kind => d.Kind;
    public string Name => d.Name;
    public string StatusText => d.Status switch { DiffStatus.OnlyInSource => "Create", DiffStatus.OnlyInTarget => "Drop", DiffStatus.Different => "Alter", _ => "Same" };
    public IBrush StatusBrush => Ui.Status(d.Status switch { DiffStatus.OnlyInSource => "add", DiffStatus.OnlyInTarget => "remove", DiffStatus.Different => "change", _ => "" });
    public bool HasNotes => d.Notes.Count > 0;
    public string Notes => string.Join("\n", d.Notes);
    public bool IsChecked
    {
        get => d.Selected;
        set { if (d.Selected != value) { d.Selected = value; OnPropertyChanged(); Changed?.Invoke(); } }
    }
    public event Action? Changed;
}

public sealed partial class SchemaCompareViewModel : DocumentViewModel
{
    public EndpointVm Source { get; } = new("Source", false, true);
    public EndpointVm Target { get; } = new("Target", false, true);
    public ObservableCollection<DiffItemVm> Items { get; } = new();
    private List<SchemaDifference> _all = new();
    private string _sourceName = "", _targetName = "";

    [ObservableProperty] private DiffItemVm? _selected;
    [ObservableProperty] private string? _summary;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _script = "";
    [ObservableProperty] private bool _showIdentical;
    [ObservableProperty] private string _filter = "";

    public SchemaCompareViewModel(DbTarget? source)
    {
        Title = "Schema compare";
        Icon = MaterialIconKind.CompareHorizontal;
        Source.Init(source);
        Target.Init(source);
    }

    partial void OnShowIdenticalChanged(bool value) => Apply();
    partial void OnFilterChanged(string value) => Apply();

    public async Task CompareAsync()
    {
        var schemas = Source.SelectedSchemas;
        if (Source.Server == null || Target.Server == null || Source.Database == null || Target.Database == null || schemas.Count == 0)
        { Error = "Choose a source and a target database first."; return; }
        IsBusy = true;
        Error = null;
        Summary = "Comparing…";
        try
        {
            var progress = new Progress<string>(s => Summary = s);
            var src = await Task.Run(() => SchemaCompare.SnapshotAsync(Source.Server, Source.Database, schemas, progress));
            // objects are matched by schema and name, so the same schemas are read on both sides; keep the target picker truthful
            if (Target.Schema != Source.Schema && (Source.Schema == EndpointVm.AllSchemas ? Target.Schemas.Contains(EndpointVm.AllSchemas) : Target.Schemas.Contains(Source.Schema ?? "")))
                Target.Schema = Source.Schema;
            var tgt = await Task.Run(() => SchemaCompare.SnapshotAsync(Target.Server, Target.Database, schemas, progress));
            _all = SchemaCompare.Compare(src, tgt, includeIdentical: true);
            _sourceName = Source.Display;
            _targetName = Target.Display;
            var changed = _all.Count(d => d.Status != DiffStatus.Identical);
            Summary = changed == 0
                ? $"No differences in {src.Objects.Count} objects."
                : $"{changed} difference(s): {_all.Count(d => d.Status == DiffStatus.OnlyInSource)} to create, {_all.Count(d => d.Status == DiffStatus.Different)} to alter, {_all.Count(d => d.Status == DiffStatus.OnlyInTarget)} to drop · {_all.Count(d => d.Status == DiffStatus.Identical)} identical";
            Subtitle = $"{_sourceName} → {_targetName}";
            Apply();
        }
        catch (Exception ex) { Error = ex.Message; Summary = null; }
        finally { IsBusy = false; }
    }

    private void Apply()
    {
        Items.Clear();
        foreach (var d in _all.Where(d => (ShowIdentical || d.Status != DiffStatus.Identical) &&
                                          (Filter.Length == 0 || d.Name.Contains(Filter, StringComparison.OrdinalIgnoreCase) || d.Kind.Contains(Filter, StringComparison.OrdinalIgnoreCase))))
        {
            var vm = new DiffItemVm(d);
            vm.Changed += () => OnItemToggled(vm);
            Items.Add(vm);
        }
        Selected = Items.FirstOrDefault();
        RebuildScript();
    }

    private bool _cascading;

    /// <summary>Constraints, indexes and triggers follow their table when the table is (un)ticked.</summary>
    private void OnItemToggled(DiffItemVm item)
    {
        if (!_cascading && item.Kind == "Table")
        {
            var o = item.Diff.Source ?? item.Diff.Target!;
            _cascading = true;
            foreach (var child in Items.Where(i => (i.Diff.Source ?? i.Diff.Target!) is { Table: { } tb } c && tb == o.Name && c.Schema == o.Schema))
                child.IsChecked = item.IsChecked;
            foreach (var d in _all.Where(d => (d.Source ?? d.Target!) is { Table: { } tb } c && tb == o.Name && c.Schema == o.Schema))
                d.Selected = item.IsChecked;
            _cascading = false;
        }
        if (!_cascading) RebuildScript();
    }

    public void SetAll(bool on)
    {
        foreach (var i in Items.Where(i => i.Diff.Status != DiffStatus.Identical)) i.IsChecked = on;
        RebuildScript();
    }

    private void RebuildScript() => Script = _all.Any(d => d.Selected && d.Status != DiffStatus.Identical)
        ? SchemaCompare.MigrationScript(_all, _sourceName, _targetName)
        : "-- Nothing selected.";

    public void OpenScript()
    {
        if (Target.Profile == null) return;
        Main.OpenQuery(Target.Profile, Target.Database, Script, "migration.sql");
    }

    public async Task ApplyAsync()
    {
        var t = Target.Target;
        if (t == null) return;
        var sql = await Dialogs.SqlPreviewAsync($"Apply migration to {Target.Display}", Script, "Apply", danger: true,
            note: "Statements run in order and stop at the first error. The main part runs in one transaction.");
        if (sql == null) return;
        IsBusy = true;
        try
        {
            await using var s = new QuerySession(t.Server, t.Database);
            var sink = new CollectingSink();
            var res = await Task.Run(() => s.ExecuteAsync(sql, sink, new ExecOptions { StopOnError = true }));
            var err = sink.Messages.FirstOrDefault(m => m.Level == MessageLevel.Error);
            if (err != null)
            {
                await Dialogs.ErrorAsync("Migration failed", err.Text, err.Detail);
                return;
            }
            Dialogs.Notify("Migration applied", NotifyLevel.Success);
            AppServices.Caches.Invalidate(t.Server, t.Database);
        }
        catch (Exception ex)
        {
            await Dialogs.ErrorAsync("Migration failed", ex.Message);
            return;
        }
        finally { IsBusy = false; }
        await CompareAsync();
    }
}

public sealed class SchemaCompareView : UserControl
{
    private readonly SqlEditor _src = new() { IsReadOnly = true };
    private readonly SqlEditor _tgt = new() { IsReadOnly = true };
    private readonly SqlEditor _step = new() { IsReadOnly = true };
    private readonly SqlEditor _script = new() { IsReadOnly = true };
    private SchemaCompareViewModel? _vm;

    public SchemaCompareView()
    {
        Background = Ui.Res("Bg0");
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as SchemaCompareViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        Build(_vm);
        ShowSelected();
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SchemaCompareViewModel.Selected)) ShowSelected();
        if (e.PropertyName == nameof(SchemaCompareViewModel.Script)) _script.Text = _vm!.Script;
    }

    private void ShowSelected()
    {
        var d = _vm?.Selected?.Diff;
        _src.Text = d?.Source?.Definition ?? (d == null ? "" : "-- not in source");
        _tgt.Text = d?.Target?.Definition ?? (d == null ? "" : "-- not in target");
        _step.Text = d == null ? "" : (d.Notes.Count > 0 ? string.Join("\n", d.Notes.Select(n => "-- " + n)) + "\n" : "") + d.Script;
    }

    private void Build(SchemaCompareViewModel vm)
    {
        var compare = Ui.Primary("Compare", () => _ = vm.CompareAsync(), MaterialIconKind.CompareHorizontal);
        var swap = Ui.Tool(MaterialIconKind.SwapVertical, "Swap", () =>
        {
            var (srcT, srcS) = (vm.Source.Target, vm.Source.Schema);
            vm.Source.Init(vm.Target.Target, vm.Target.Schema);
            vm.Target.Init(srcT, srcS);
        }, "Swap source and target");
        var pickers = new StackPanel { Spacing = 2, Children = { new EndpointPicker(vm.Source), new EndpointPicker(vm.Target) } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Children = { compare, swap } };
        var header = new DockPanel { Margin = new Thickness(14, 10) };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(pickers);

        var summary = new TextBlock { Classes = { "dim" }, Margin = new Thickness(14, 0, 14, 6), TextWrapping = TextWrapping.Wrap, [!TextBlock.TextProperty] = new Binding(nameof(SchemaCompareViewModel.Summary)) };
        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(14, 0, 14, 6), TextWrapping = TextWrapping.Wrap, [!TextBlock.TextProperty] = new Binding(nameof(SchemaCompareViewModel.Error)), [!IsVisibleProperty] = new Binding(nameof(SchemaCompareViewModel.Error)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };

        // left: list of differences
        var list = new ListBox { Classes = { "flat" }, [!ItemsControl.ItemsSourceProperty] = new Binding(nameof(SchemaCompareViewModel.Items)), [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(SchemaCompareViewModel.Selected)) };
        list.ItemTemplate = new FuncDataTemplate<DiffItemVm>((d, _) =>
        {
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,64,Auto,*,Auto"), Margin = new Thickness(6, 0), Height = 28 };
            var cb = new CheckBox { [!ToggleButton.IsCheckedProperty] = new Binding(nameof(DiffItemVm.IsChecked)), VerticalAlignment = VerticalAlignment.Center, IsEnabled = d?.Diff.Status != DiffStatus.Identical };
            var chip = new Border { Classes = { "chip" }, Margin = new Thickness(4, 0), Child = new TextBlock { Text = d?.StatusText, FontSize = 11, Foreground = d?.StatusBrush, FontWeight = FontWeight.SemiBold }, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            var kind = new TextBlock { Text = d?.Kind, Classes = { "faint" }, FontSize = 12, Width = 96, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { Text = d?.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            var warn = new AppIcon { Kind = MaterialIconKind.AlertOutline, Width = 15, Height = 15, Foreground = Icons.Brush("#F5B547"), IsVisible = d?.HasNotes == true, VerticalAlignment = VerticalAlignment.Center };
            if (d?.HasNotes == true) ToolTip.SetTip(warn, d.Notes);
            Grid.SetColumn(chip, 1); Grid.SetColumn(kind, 2); Grid.SetColumn(name, 3); Grid.SetColumn(warn, 4);
            g.Children.Add(cb); g.Children.Add(chip); g.Children.Add(kind); g.Children.Add(name); g.Children.Add(warn);
            return g;
        });
        var filter = new TextBox { Classes = { "search" }, PlaceholderText = "Filter objects", Width = 180, [!TextBox.TextProperty] = new Binding(nameof(SchemaCompareViewModel.Filter)) };
        var identical = new CheckBox { Content = new TextBlock { Text = "Identical" }, [!ToggleButton.IsCheckedProperty] = new Binding(nameof(SchemaCompareViewModel.ShowIdentical)), VerticalAlignment = VerticalAlignment.Center };
        var listBar = Ui.Toolbar(filter, Ui.Tool(MaterialIconKind.CheckAll, null, () => vm.SetAll(true), "Select all"), Ui.Tool(MaterialIconKind.CheckboxBlankOutline, null, () => vm.SetAll(false), "Select none"), identical);
        var left = new DockPanel();
        DockPanel.SetDock(listBar, Dock.Top);
        left.Children.Add(listBar);
        left.Children.Add(list);

        // right: details and script
        Control Pane(string title, Control c)
        {
            var d = new DockPanel();
            var t = new TextBlock { Text = title, Classes = { "section" }, Margin = new Thickness(10, 6) };
            DockPanel.SetDock(t, Dock.Top);
            d.Children.Add(t);
            d.Children.Add(c);
            return d;
        }
        var defs = Ui.Split(Pane("Source", _src), Pane("Target", _tgt), true);
        var detail = Ui.Split(defs, Pane("Statements for this object", _step), false, "2*,Auto,*");
        var scriptBar = Ui.Toolbar(
            Ui.Tool(MaterialIconKind.FileDocumentEditOutline, "Open in query tab", vm.OpenScript),
            Ui.Tool(MaterialIconKind.ContentCopy, "Copy", () => _ = Dialogs.CopyTextAsync(vm.Script)),
            Ui.Tool(MaterialIconKind.ContentSave, "Save…", () => _ = SaveAsync(vm)),
            Ui.Sep(),
            Ui.Tool(MaterialIconKind.DatabaseArrowRight, "Apply to target…", () => _ = vm.ApplyAsync()));
        var script = new DockPanel();
        DockPanel.SetDock(scriptBar, Dock.Top);
        script.Children.Add(scriptBar);
        script.Children.Add(_script);
        var tabs = new TabControl { Classes = { "inner" }, Items = { new TabItem { Header = "Differences", Content = detail }, new TabItem { Header = "Migration script", Content = script } } };

        var body = Ui.Split(new Border { BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(0, 0, 1, 0), Child = left }, tabs, true, "420,Auto,*");
        var top = new StackPanel { Children = { header, summary, error } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(new Border { BorderBrush = Ui.Res("BorderBrush"), BorderThickness = new Thickness(0, 1, 0, 0), Child = body });
        Content = root;
        _script.Text = vm.Script;
    }

    private static async Task SaveAsync(SchemaCompareViewModel vm)
    {
        var path = await Dialogs.SaveFileAsync("Save migration", "migration.sql", ("SQL script", new[] { "*.sql" }));
        if (path == null) return;
        try
        {
            await File.WriteAllTextAsync(path, vm.Script);
            Dialogs.Notify($"Saved {Path.GetFileName(path)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Save migration", ex.Message); }
    }
}

// ====================================================================== data compare

public sealed partial class DataCompareViewModel : DocumentViewModel
{
    public EndpointVm Source { get; } = new("Source", true, false);
    public EndpointVm Target { get; } = new("Target", true, false);
    [ObservableProperty] private string _keyColumns = "";
    [ObservableProperty] private DataCompareResult? _result;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string? _progressText;
    [ObservableProperty] private ListGridSource? _rows;
    [ObservableProperty] private string _show = "All";
    [ObservableProperty] private bool _doInsert = true;
    [ObservableProperty] private bool _doUpdate = true;
    [ObservableProperty] private bool _doDelete = true;
    public static IReadOnlyList<string> ShowOptions { get; } = new[] { "All", "Different", "Only in source", "Only in target" };

    public DataCompareViewModel(DbTarget? source, string? schema, string? table)
    {
        Title = "Data compare";
        Icon = MaterialIconKind.TableEye;
        Source.Init(source, schema, table);
        Target.Init(source, schema, table);
    }

    partial void OnShowChanged(string value) => BuildRows();

    public async Task CompareAsync()
    {
        if (Source.Server == null || Target.Server == null || Source.Table == null || Target.Table == null)
        { Error = "Choose the source and target tables first."; return; }
        IsBusy = true;
        Error = null;
        try
        {
            var s = new DataTableRef(Source.Server, Source.Database!, Source.Schema!, Source.Table);
            var t = new DataTableRef(Target.Server, Target.Database!, Target.Schema!, Target.Table);
            var keys = KeyColumns.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            var progress = new Progress<string>(p => ProgressText = p);
            Result = await Task.Run(() => DataCompare.CompareAsync(s, t, keys.Count > 0 ? keys : null, 2000, progress));
            KeyColumns = string.Join(", ", Result.KeyColumns);
            ProgressText = $"Compared {Result.Total:N0} rows in {Result.Elapsed.TotalSeconds:0.0}s";
            Subtitle = $"{s.Display} → {t.Display}";
            BuildRows();
        }
        catch (Exception ex) { Error = ex.Message; ProgressText = null; }
        finally { IsBusy = false; }
    }

    private void BuildRows()
    {
        var r = Result;
        if (r == null) { Rows = null; return; }
        var cols = new List<GridColumn> { new() { Name = "Status", TypeName = "text" } };
        cols.AddRange(r.Columns.Select(c => new GridColumn { Name = c, TypeName = "text", IsKey = r.KeyColumns.Contains(c) }));
        var rows = new List<string?[]>();
        foreach (var d in r.Rows)
        {
            if (Show == "Different" && d.Status != DiffStatus.Different) continue;
            if (Show == "Only in source" && d.Status != DiffStatus.OnlyInSource) continue;
            if (Show == "Only in target" && d.Status != DiffStatus.OnlyInTarget) continue;
            var row = new string?[cols.Count];
            row[0] = d.Status switch { DiffStatus.Different => "different", DiffStatus.OnlyInSource => "only in source", _ => "only in target" };
            for (int i = 0; i < r.Columns.Count; i++)
                row[i + 1] = d.Status == DiffStatus.Different && d.Changed.Contains(i) ? $"{d.Source![i] ?? "NULL"}  →  {d.Target![i] ?? "NULL"}" : (d.Source ?? d.Target)![i];
            rows.Add(row);
        }
        Rows = new ListGridSource(cols, rows);
    }

    private DataSyncOptions Options => new(DoInsert, DoUpdate, DoDelete);

    public async Task OpenScriptAsync()
    {
        if (Result == null || Target.Profile == null) return;
        var count = (DoInsert ? Result.OnlyInSource.Count : 0) + (DoUpdate ? Result.Different.Count : 0) + (DoDelete ? Result.OnlyInTarget.Count : 0);
        if (count > 20000)
        {
            var path = await Dialogs.SaveFileAsync("Save sync script", $"{Result.Target.Table}_sync.sql", ("SQL script", new[] { "*.sql" }));
            if (path == null) return;
            await using var w = new StreamWriter(path);
            await DataCompare.WriteScriptAsync(Result, w, Options);
            Dialogs.Notify($"Saved {count:N0} statements to {Path.GetFileName(path)}", NotifyLevel.Success);
            return;
        }
        var sw = new StringWriter();
        await DataCompare.WriteScriptAsync(Result, sw, Options);
        Main.OpenQuery(Target.Profile, Target.Database, sw.ToString(), $"{Result.Target.Table}_sync.sql");
    }

    public async Task ApplyAsync()
    {
        var r = Result;
        if (r == null) return;
        var count = (DoInsert ? r.OnlyInSource.Count : 0) + (DoUpdate ? r.Different.Count : 0) + (DoDelete ? r.OnlyInTarget.Count : 0);
        if (count == 0) { Dialogs.Notify("Nothing to synchronize"); return; }
        if (!await Dialogs.ConfirmAsync("Synchronize data", $"Run {count:N0} statement(s) on {r.Target.Display} in one transaction?", "Synchronize", danger: true)) return;
        var opt = Options;
        TaskCenter.Run($"Sync {r.Target.Table}", async (task, ct) =>
        {
            var n = await DataCompare.ApplyAsync(r, opt, new Progress<string>(p => task.Report(-1, p)), ct);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = CompareAsync());
            return $"{n:N0} statements applied";
        }, r.Target.Display);
    }
}

public sealed class DataCompareView : UserControl
{
    private DataCompareViewModel? _vm;
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly StackPanel _tiles = new() { Orientation = Orientation.Horizontal };

    public DataCompareView() => Background = Ui.Res("Bg0");

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as DataCompareViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        Build(_vm);
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DataCompareViewModel.Rows)) _grid.Source = _vm!.Rows;
        if (e.PropertyName == nameof(DataCompareViewModel.Result)) Tiles();
    }

    private void Tiles()
    {
        _tiles.Children.Clear();
        var r = _vm?.Result;
        if (r == null) return;
        _tiles.Children.Add(Ui.Tile("Identical", r.Identical.ToString("N0")));
        _tiles.Children.Add(Ui.Tile("Different", r.Different.Count.ToString("N0"), r.Different.Count > 0 ? Ui.Status("change") : null, "will be updated"));
        _tiles.Children.Add(Ui.Tile("Only in source", r.OnlyInSource.Count.ToString("N0"), r.OnlyInSource.Count > 0 ? Ui.Status("add") : null, "will be inserted"));
        _tiles.Children.Add(Ui.Tile("Only in target", r.OnlyInTarget.Count.ToString("N0"), r.OnlyInTarget.Count > 0 ? Ui.Status("remove") : null, "will be deleted"));
        _tiles.Children.Add(Ui.Tile("Key", string.Join(", ", r.KeyColumns), null, $"{r.Columns.Count} common columns"));
    }

    private void Build(DataCompareViewModel vm)
    {
        var keys = new TextBox { Width = 200, PlaceholderText = "Key columns (auto)", [!TextBox.TextProperty] = new Binding(nameof(DataCompareViewModel.KeyColumns)) };
        var compare = Ui.Primary("Compare", () => _ = vm.CompareAsync(), MaterialIconKind.TableEye);
        var pickers = new StackPanel { Spacing = 2, Children = { new EndpointPicker(vm.Source), new EndpointPicker(vm.Target) } };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0), Children = { keys, compare } };
        var header = new DockPanel { Margin = new Thickness(14, 10) };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        header.Children.Add(pickers);
        var progress = new TextBlock { Classes = { "dim" }, Margin = new Thickness(14, 0, 14, 6), [!TextBlock.TextProperty] = new Binding(nameof(DataCompareViewModel.ProgressText)) };
        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(14, 0, 14, 6), TextWrapping = TextWrapping.Wrap, [!TextBlock.TextProperty] = new Binding(nameof(DataCompareViewModel.Error)), [!IsVisibleProperty] = new Binding(nameof(DataCompareViewModel.Error)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var tilesHost = new ScrollViewer { Content = _tiles, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Margin = new Thickness(14, 0, 14, 8) };

        CheckBox Opt(string text, string path) => new() { Content = new TextBlock { Text = text }, [!ToggleButton.IsCheckedProperty] = new Binding(path), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0) };
        var show = new ComboBox { ItemsSource = DataCompareViewModel.ShowOptions, [!SelectingItemsControl.SelectedItemProperty] = new Binding(nameof(DataCompareViewModel.Show)), MinWidth = 140 };
        var bar = Ui.Toolbar(Ui.Label("Show"), show, Ui.Sep(), Opt("Insert", nameof(DataCompareViewModel.DoInsert)), Opt("Update", nameof(DataCompareViewModel.DoUpdate)), Opt("Delete", nameof(DataCompareViewModel.DoDelete)), Ui.Sep(),
            Ui.Tool(MaterialIconKind.FileDocumentEditOutline, "Sync script", () => _ = vm.OpenScriptAsync()),
            Ui.Tool(MaterialIconKind.DatabaseSync, "Synchronize target…", () => _ = vm.ApplyAsync()),
            Ui.Label("Preview shows up to 2,000 differing rows; the script covers all of them.", "faint"));

        var top = new StackPanel { Children = { header, progress, error, tilesHost, bar } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_grid);
        Content = root;
        _grid.Source = vm.Rows;
        Tiles();
    }
}
