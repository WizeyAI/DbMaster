using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Controls.Data;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Admin;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using DbMaster.Core.Transfer;
using Material.Icons;

namespace DbMaster.App.Tools;

// ====================================================================== LISTEN / NOTIFY

public sealed partial class NotifyConsoleViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    private NotifyListener? _listener;
    public ListGridSource Log { get; } = new(new[] { "Time", "Direction", "Channel", "Payload", "PID" }.Select((c, i) => new GridColumn { Name = c, TypeName = i == 4 ? "integer" : "text", TypeOid = i == 4 ? 23u : 25u }).ToList(), new());
    [ObservableProperty] private string _channel = "";
    [ObservableProperty] private string _payload = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private List<string> _channels = new();
    [ObservableProperty] private int _count;

    public NotifyConsoleViewModel(DbTarget target)
    {
        Target = target;
        Title = "Notifications";
        Subtitle = target.Label;
        Icon = MaterialIconKind.BellRingOutline;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override IBrush? AccentBrush => ColorOf(Target.Profile);
    public override string? StatusText => _listener == null ? "Not listening" : $"{Target.Label} · backend {_listener.BackendPid} · {Count} message(s)";

    public async Task StartAsync()
    {
        try
        {
            _listener = await NotifyListener.StartAsync(Target.Server, Target.Database);
            _listener.Received += m => Dispatcher.UIThread.Post(() => Add(m));
            _listener.Failed += ex => Dispatcher.UIThread.Post(() => Error = "Listener stopped: " + ex.Message);
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    private void Add(NotifyMessage m)
    {
        Log.Append(new[] { new[] { m.At.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), m.Sent ? "sent" : "received", m.Channel, m.Payload, m.Pid.ToString(CultureInfo.InvariantCulture) } });
        Count++;
        OnPropertyChanged(nameof(StatusText));
    }

    public async Task ListenAsync()
    {
        var ch = Channel.Trim();
        if (_listener == null || ch.Length == 0) return;
        try
        {
            await _listener.ListenAsync(ch);
            Channels = _listener.Channels.Order().ToList();
            Error = null;
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public async Task UnlistenAsync(string ch)
    {
        if (_listener == null) return;
        await _listener.UnlistenAsync(ch);
        Channels = _listener.Channels.Order().ToList();
    }

    public async Task SendAsync()
    {
        var ch = Channel.Trim();
        if (_listener == null || ch.Length == 0) return;
        try
        {
            var m = await _listener.NotifyAsync(ch, Payload.Length == 0 ? null : Payload);
            if (!_listener.Channels.Contains(ch)) Add(m);
            Error = null;
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    public void Clear() { Log.ReplaceRows(new()); Count = 0; }

    public override async Task OnClosedAsync()
    {
        if (_listener != null) await _listener.DisposeAsync();
        _listener = null;
    }
}

public sealed class NotifyConsoleView : UserControl
{
    private NotifyConsoleViewModel? _vm;
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly StackPanel _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };

    public NotifyConsoleView() => Background = Ui.Res("Bg0");

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as NotifyConsoleViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        Build(_vm);
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NotifyConsoleViewModel.Channels)) Chips();
    }

    private void Chips()
    {
        _chips.Children.Clear();
        if (_vm!.Channels.Count == 0) _chips.Children.Add(new TextBlock { Text = "Not listening to any channel yet.", Classes = { "faint" }, VerticalAlignment = VerticalAlignment.Center });
        foreach (var ch in _vm.Channels)
        {
            var c = ch;
            var x = Ui.Tool(MaterialIconKind.Close, null, () => _ = _vm.UnlistenAsync(c), "Stop listening");
            x.Padding = new Thickness(2);
            _chips.Children.Add(new Border { Classes = { "chip" }, Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { new TextBlock { Text = ch, VerticalAlignment = VerticalAlignment.Center }, x } } });
        }
    }

    private void Build(NotifyConsoleViewModel vm)
    {
        var channel = new TextBox { Width = 200, PlaceholderText = "channel", [!TextBox.TextProperty] = new Avalonia.Data.Binding(nameof(NotifyConsoleViewModel.Channel)) };
        channel.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = vm.ListenAsync(); };
        var payload = new TextBox { Width = 320, PlaceholderText = "payload (optional)", [!TextBox.TextProperty] = new Avalonia.Data.Binding(nameof(NotifyConsoleViewModel.Payload)) };
        payload.KeyDown += (_, e) => { if (e.Key == Key.Enter) _ = vm.SendAsync(); };
        var bar = Ui.Toolbar(channel,
            Ui.Tool(MaterialIconKind.EarHearing, "Listen", () => _ = vm.ListenAsync()),
            Ui.Sep(), payload,
            Ui.Tool(MaterialIconKind.Send, "Notify", () => _ = vm.SendAsync()),
            Ui.Sep(),
            Ui.Tool(MaterialIconKind.DeleteSweepOutline, "Clear", vm.Clear));
        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(14, 4), [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(NotifyConsoleViewModel.Error)), [!IsVisibleProperty] = new Avalonia.Data.Binding(nameof(NotifyConsoleViewModel.Error)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var chipsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(14, 8), Children = { new TextBlock { Text = "Listening", Classes = { "section" }, VerticalAlignment = VerticalAlignment.Center }, _chips } };
        var top = new StackPanel { Children = { bar, error, chipsRow } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_grid);
        Content = root;
        _grid.Source = vm.Log;
        Chips();
    }
}

// ====================================================================== mock data

public sealed partial class MockDataViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public DbObject Table { get; }
    [ObservableProperty] private List<MockColumn> _plan = new();
    [ObservableProperty] private int _rows = 1000;
    [ObservableProperty] private int _seed = 42;
    [ObservableProperty] private ListGridSource? _preview;
    [ObservableProperty] private string? _error;

    public MockDataViewModel(DbTarget target, DbObject table)
    {
        Target = target;
        Table = table;
        Title = $"Mock data · {table.Name}";
        Subtitle = target.Label;
        Icon = MaterialIconKind.Creation;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override IBrush? AccentBrush => ColorOf(Target.Profile);

    public async Task LoadAsync()
    {
        try
        {
            Plan = await MockData.PlanAsync(Target.Server, Target.Database, Table.Schema, Table.Name);
            RefreshPreview();
        }
        catch (Exception ex) { Error = ex.Message; }
    }

    partial void OnSeedChanged(int value) => RefreshPreview();

    public void RefreshPreview()
    {
        var cols = Plan.Where(c => c.Kind != MockKind.Default).ToList();
        Preview = new ListGridSource(cols.Select(c => new GridColumn { Name = c.Name, TypeName = c.DataType }).ToList(), MockData.Generate(Plan, 25, Seed).ToList());
    }

    public void Generate()
    {
        var plan = Plan;
        var n = Rows;
        var seed = Seed;
        var t = Target;
        var table = Table;
        var bg = TaskCenter.Run($"Generate {n:N0} rows into {table.Name}", async (task, ct) =>
        {
            var res = await MockData.InsertAsync(t.Server, t.Database, table.Schema, table.Name, plan, n, seed,
                new Progress<TransferProgress>(p => task.Report(p.Fraction, $"{p.Rows:N0} rows")), ct);
            if (!res.Success) throw new InvalidOperationException(res.Error);
            return $"{res.Rows:N0} rows in {res.Elapsed.TotalSeconds:0.0}s";
        }, t.Label);
        bg.OpenResult = () => Main.OpenTableAsync(t, table);
    }
}

public sealed class MockDataView : UserControl
{
    private MockDataViewModel? _vm;
    private readonly StackPanel _rows = new() { Spacing = 3, Margin = new Thickness(14, 6) };
    private readonly DataGridView _preview = new();

    public MockDataView() => Background = Ui.Res("Bg0");

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as MockDataViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        Build(_vm);
        Fill();
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MockDataViewModel.Plan)) Fill();
        if (e.PropertyName == nameof(MockDataViewModel.Preview)) _preview.Source = _vm!.Preview;
    }

    private void Build(MockDataViewModel vm)
    {
        var count = new NumericUpDown { Minimum = 1, Maximum = 100_000_000, Increment = 1000, FormatString = "N0", Width = 150, Value = vm.Rows };
        count.ValueChanged += (_, _) => vm.Rows = (int)(count.Value ?? 1);
        var seed = new NumericUpDown { Minimum = 0, Maximum = int.MaxValue, Increment = 1, FormatString = "0", Width = 110, Value = vm.Seed };
        seed.ValueChanged += (_, _) => vm.Seed = (int)(seed.Value ?? 0);
        var bar = Ui.Toolbar(Ui.Label("Rows"), count, Ui.Label("Seed"), seed, Ui.Sep(),
            Ui.Tool(MaterialIconKind.Refresh, "Preview", vm.RefreshPreview),
            Ui.Primary("Generate", vm.Generate, MaterialIconKind.Creation),
            Ui.Label("Rows load with COPY in one transaction; foreign keys use existing parent rows.", "faint"));
        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(14, 4), [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(MockDataViewModel.Error)), [!IsVisibleProperty] = new Avalonia.Data.Binding(nameof(MockDataViewModel.Error)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("180,160,170,70,90,90,*"), Margin = new Thickness(14, 8, 14, 0) };
        string[] titles = { "Column", "Type", "Generator", "Null %", "Min", "Max", "Note" };
        for (int i = 0; i < titles.Length; i++) { var t = new TextBlock { Text = titles[i], Classes = { "section" } }; Grid.SetColumn(t, i); head.Children.Add(t); }
        var planPane = new DockPanel();
        var top = new StackPanel { Children = { bar, error, head } };
        DockPanel.SetDock(top, Dock.Top);
        planPane.Children.Add(top);
        planPane.Children.Add(new ScrollViewer { Content = _rows });
        var previewPane = new DockPanel();
        var pt = new TextBlock { Text = "Preview (first 25 rows for this seed)", Classes = { "section" }, Margin = new Thickness(14, 6) };
        DockPanel.SetDock(pt, Dock.Top);
        previewPane.Children.Add(pt);
        previewPane.Children.Add(_preview);
        Content = Ui.Split(planPane, previewPane, false, "*,Auto,*");
        _preview.Source = vm.Preview;
    }

    private void Fill()
    {
        var vm = _vm!;
        _rows.Children.Clear();
        foreach (var c in vm.Plan)
        {
            var col = c;
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("180,160,170,70,90,90,*"), Height = 30 };
            g.Children.Add(new TextBlock { Text = c.Name + (c.NotNull ? " *" : ""), VerticalAlignment = VerticalAlignment.Center, FontWeight = c.Unique ? FontWeight.SemiBold : FontWeight.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            var type = new TextBlock { Text = c.DataType, Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(type, 1); g.Children.Add(type);
            var kind = new ComboBox { ItemsSource = MockColumn.AllKinds, SelectedItem = c.Kind, Width = 160, VerticalAlignment = VerticalAlignment.Center };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is MockKind k) { col.Kind = k; vm.RefreshPreview(); } };
            Grid.SetColumn(kind, 2); g.Children.Add(kind);
            TextBox Num(string text, Action<string> set, int column)
            {
                var tb = new TextBox { Text = text, Width = 62, Padding = new Thickness(4, 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                tb.LostFocus += (_, _) => { set(tb.Text ?? ""); vm.RefreshPreview(); };
                Grid.SetColumn(tb, column);
                g.Children.Add(tb);
                return tb;
            }
            Num(c.NullPercent.ToString(CultureInfo.InvariantCulture), s => col.NullPercent = Math.Clamp(int.TryParse(s, out var v) ? v : 0, 0, 100), 3).IsEnabled = !c.NotNull;
            var numeric = c.Kind is MockKind.Integer or MockKind.Decimal or MockKind.RowNumber;
            var min = Num(c.Min.ToString(CultureInfo.InvariantCulture), s => { if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) col.Min = v; }, 4);
            var max = Num(c.Max.ToString(CultureInfo.InvariantCulture), s => { if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) col.Max = v; }, 5);
            min.IsVisible = max.IsVisible = numeric;
            kind.SelectionChanged += (_, _) => min.IsVisible = max.IsVisible = col.Kind is MockKind.Integer or MockKind.Decimal or MockKind.RowNumber;
            var note = new TextBlock { Text = c.Note ?? (c.Kind is MockKind.Values ? string.Join(", ", c.Values.Take(6)) : c.Kind == MockKind.Constant ? c.Constant : ""), Classes = { "faint" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(note, 6); g.Children.Add(note);
            _rows.Children.Add(g);
        }
    }
}

// ====================================================================== large objects

public sealed partial class LargeObjectsViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    [ObservableProperty] private ListGridSource? _list;
    [ObservableProperty] private string? _error;
    private List<LargeObjectInfo> _items = new();

    public LargeObjectsViewModel(DbTarget target)
    {
        Target = target;
        Title = "Large objects";
        Subtitle = target.Label;
        Icon = MaterialIconKind.FileCabinet;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override IBrush? AccentBrush => ColorOf(Target.Profile);
    public override string? StatusText => $"{Target.Label} · {_items.Count} large object(s) · {Ui.Count(_items.Sum(i => i.SizeBytes ?? 0))} bytes";

    public async Task LoadAsync()
    {
        IsBusy = true;
        try
        {
            _items = await LargeObjects.ListAsync(Target.Server, Target.Database);
            var cols = new[] { ("OID", "oid", 26u), ("Owner", "text", 25u), ("Size (bytes)", "bigint", 20u), ("Comment", "text", 25u) }
                .Select(c => new GridColumn { Name = c.Item1, TypeName = c.Item2, TypeOid = c.Item3 }).ToList();
            List = new ListGridSource(cols, _items.Select(i => new[] { i.Oid.ToString(CultureInfo.InvariantCulture), i.Owner, i.SizeBytes?.ToString(CultureInfo.InvariantCulture), i.Comment }).ToList());
            Error = null;
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    public async Task ImportAsync()
    {
        var path = await Dialogs.OpenFileAsync("Import file as large object", ("All files", new[] { "*" }));
        if (path == null) return;
        try
        {
            var oid = await LargeObjects.ImportAsync(Target.Server, Target.Database, path, Path.GetFileName(path));
            Dialogs.Notify($"Imported as large object {oid}", NotifyLevel.Success);
            await LoadAsync();
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Import failed", ex.Message); }
    }

    public async Task ExportAsync(uint oid)
    {
        var path = await Dialogs.SaveFileAsync("Export large object", $"lo_{oid}.bin", ("All files", new[] { "*" }));
        if (path == null) return;
        try
        {
            await LargeObjects.ExportAsync(Target.Server, Target.Database, oid, path);
            Dialogs.Notify($"Saved {Path.GetFileName(path)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Export failed", ex.Message); }
    }

    public async Task UnlinkAsync(uint oid)
    {
        if (!await Dialogs.ConfirmAsync("Delete large object", $"Unlink large object {oid}? Rows that still reference it will point to nothing.", "Delete", danger: true)) return;
        try
        {
            await LargeObjects.UnlinkAsync(Target.Server, Target.Database, new[] { oid });
            await LoadAsync();
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Delete failed", ex.Message); }
    }
}

public sealed class LargeObjectsView : UserControl
{
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private LargeObjectsViewModel? _vm;

    public LargeObjectsView()
    {
        Background = Ui.Res("Bg0");
        uint? Current() => _grid.Source is ListGridSource s && _grid.CurrentRow >= 0 && _grid.CurrentRow < s.RowCount && uint.TryParse(s.RowAt(_grid.CurrentRow)[0], out var o) ? o : null;
        var bar = Ui.Toolbar(
            Ui.Tool(MaterialIconKind.Refresh, "Refresh", () => _ = _vm?.LoadAsync()),
            Ui.Tool(MaterialIconKind.FileImportOutline, "Import file…", () => _ = _vm?.ImportAsync()),
            Ui.Tool(MaterialIconKind.FileExportOutline, "Export…", () => { if (Current() is uint o) _ = _vm?.ExportAsync(o); }),
            Ui.Tool(MaterialIconKind.DeleteOutline, "Delete", () => { if (Current() is uint o) _ = _vm?.UnlinkAsync(o); }));
        var error = new SelectableTextBlock { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(14, 4), [!TextBlock.TextProperty] = new Avalonia.Data.Binding(nameof(LargeObjectsViewModel.Error)), [!IsVisibleProperty] = new Avalonia.Data.Binding(nameof(LargeObjectsViewModel.Error)) { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var top = new StackPanel { Children = { bar, error } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_grid);
        Content = root;
        _grid.CellDoubleClicked += (_, _) => { if (Current() is uint o) _ = _vm?.ExportAsync(o); };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as LargeObjectsViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        _grid.Source = _vm.List;
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LargeObjectsViewModel.List)) _grid.Source = _vm!.List;
    }
}
