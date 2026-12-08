using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.Core.Admin;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using DbMaster.Core.Transfer;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Tools;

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
        Icon = IconKind.BellRingOutline;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? StatusText => _listener == null ? "Not listening" : $"{Target.Label} · backend {_listener.BackendPid} · {Count} message(s)";

    public async Task StartAsync()
    {
        try
        {
            _listener = await NotifyListener.StartAsync(Target.Server, Target.Database);
            _listener.Received += m => UiThread.Post(() => Add(m));
            _listener.Failed += ex => UiThread.Post(() => Error = "Listener stopped: " + ex.Message);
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
    private readonly Stack _chips = new() { Orientation = Orientation.Horizontal, Spacing = 6 };

    public NotifyConsoleView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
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
        if (_vm!.Channels.Count == 0) _chips.Children.Add(new TextBlock { Text = "Not listening to any channel yet.", VerticalAlignment = VerticalAlignment.Center }.Styled("Faint"));
        foreach (var ch in _vm.Channels)
        {
            var c = ch;
            var x = Ui.Tool(IconKind.Close, null, () => _ = _vm.UnlistenAsync(c), "Stop listening");
            x.Padding = new Thickness(2);
            x.MinHeight = 18;
            x.MinWidth = 18;
            var row = new Stack { Orientation = Orientation.Horizontal, Spacing = 4 };
            row.Children.Add(new TextBlock { Text = ch, VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(x);
            _chips.Children.Add(new Border { Child = row }.Styled("Chip"));
        }
    }

    private void Build(NotifyConsoleViewModel vm)
    {
        Ui.Detach(_grid, _chips);
        var channel = new TextBox { Width = 200 }.Hint("channel");
        channel.SetBinding(TextBox.TextProperty, new Binding(nameof(NotifyConsoleViewModel.Channel)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        channel.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = vm.ListenAsync(); } };
        var payload = new TextBox { Width = 320 }.Hint("payload (optional)");
        payload.SetBinding(TextBox.TextProperty, new Binding(nameof(NotifyConsoleViewModel.Payload)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        payload.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; _ = vm.SendAsync(); } };
        var bar = Ui.Toolbar(channel,
            Ui.Tool(IconKind.EarHearing, "Listen", () => _ = vm.ListenAsync()),
            Ui.Sep(), payload,
            Ui.Tool(IconKind.Send, "Notify", () => _ = vm.SendAsync()),
            Ui.Sep(),
            Ui.Tool(IconKind.DeleteSweepOutline, "Clear", vm.Clear));
        var error = Ui.ErrorText(nameof(NotifyConsoleViewModel.Error), new Thickness(10, 3, 10, 3));
        var chipsRow = new Stack { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(10, 5, 10, 5) };
        var listening = new TextBlock { Text = "Listening", VerticalAlignment = VerticalAlignment.Center }.Styled("Section");
        listening.Margin = new Thickness(0);
        chipsRow.Children.Add(listening);
        chipsRow.Children.Add(_chips);
        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(error);
        top.Children.Add(chipsRow);
        Content = Ui.TopFill(top, _grid);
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
        Icon = IconKind.Creation;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override Brush? AccentBrush => ColorOf(Target.Profile);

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
    private const string Columns = "180,160,170,70,90,90,*";
    private MockDataViewModel? _vm;
    private readonly Stack _rows = new() { Spacing = 3, Margin = new Thickness(10, 4, 10, 4) };
    private readonly DataGridView _preview = new();

    public MockDataView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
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

    /// <summary>A numeric field (WPF has no NumericUpDown): commits on Enter or when it loses focus; bad input reverts.</summary>
    private static TextBox Number(int value, int min, int max, double width, Action<int> commit, string format)
    {
        var tb = new TextBox { Text = value.ToString(format, CultureInfo.CurrentCulture), Width = width, VerticalAlignment = VerticalAlignment.Center, HorizontalContentAlignment = HorizontalAlignment.Right };
        var last = value;
        void Commit()
        {
            if (long.TryParse((tb.Text ?? "").Trim(), NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var v))
            {
                var c = (int)Math.Clamp(v, min, max);
                if (c != last) { last = c; commit(c); }
            }
            tb.Text = last.ToString(format, CultureInfo.CurrentCulture);
        }
        tb.LostFocus += (_, _) => Commit();
        tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; Commit(); } };
        return tb;
    }

    private void Build(MockDataViewModel vm)
    {
        Ui.Detach(_rows, _preview);
        var count = Number(vm.Rows, 1, 100_000_000, 120, v => vm.Rows = v, "N0");
        var seed = Number(vm.Seed, 0, int.MaxValue, 90, v => vm.Seed = v, "0");
        var bar = Ui.Toolbar(Ui.Label("Rows"), count, Ui.Label("Seed"), seed, Ui.Sep(),
            Ui.Tool(IconKind.Refresh, "Preview", vm.RefreshPreview),
            Ui.Primary("Generate", vm.Generate, IconKind.Creation),
            Ui.Label("Rows load with COPY in one transaction; foreign keys use existing parent rows.", "faint"));
        var error = Ui.ErrorText(nameof(MockDataViewModel.Error), new Thickness(10, 3, 10, 3));
        var head = new Grid { Margin = new Thickness(10, 5, 10, 0) }.Cols(Columns);
        string[] titles = { "Column", "Type", "Generator", "Null %", "Min", "Max", "Note" };
        for (int i = 0; i < titles.Length; i++)
        {
            var t = new TextBlock { Text = titles[i] }.Styled("Section");
            t.Margin = new Thickness(0, 4, 0, 3);
            head.Children.Add(t.At(0, i));
        }
        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(error);
        top.Children.Add(head);
        var planPane = Ui.TopFill(top, new ScrollViewer { Content = _rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
        var pt = new TextBlock { Text = "Preview (first 25 rows for this seed)" }.Styled("Section");
        pt.Margin = new Thickness(10, 4, 10, 4);
        var previewPane = Ui.TopFill(pt, _preview);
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
            var g = new Grid { Height = 28 }.Cols(Columns);
            g.Children.Add(new TextBlock { Text = c.Name + (c.NotNull ? " *" : ""), VerticalAlignment = VerticalAlignment.Center, FontWeight = c.Unique ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis });
            var type = new TextBlock { Text = c.DataType, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }.Styled("Dim");
            g.Children.Add(type.At(0, 1));
            var kind = new ComboBox { ItemsSource = MockColumn.AllKinds, SelectedItem = c.Kind, Width = 160, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
            kind.SelectionChanged += (_, _) => { if (kind.SelectedItem is MockKind k) { col.Kind = k; vm.RefreshPreview(); } };
            g.Children.Add(kind.At(0, 2));
            TextBox Num(string text, Action<string> set, int column)
            {
                var tb = new TextBox { Text = text, Width = 62, Padding = new Thickness(4, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                tb.LostFocus += (_, _) => { set(tb.Text ?? ""); vm.RefreshPreview(); };
                tb.KeyDown += (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; set(tb.Text ?? ""); vm.RefreshPreview(); } };
                g.Children.Add(tb.At(0, column));
                return tb;
            }
            Num(c.NullPercent.ToString(CultureInfo.InvariantCulture), s => col.NullPercent = Math.Clamp(int.TryParse(s, out var v) ? v : 0, 0, 100), 3).IsEnabled = !c.NotNull;
            var numeric = c.Kind is MockKind.Integer or MockKind.Decimal or MockKind.RowNumber;
            var min = Num(c.Min.ToString(CultureInfo.InvariantCulture), s => { if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) col.Min = v; }, 4);
            var max = Num(c.Max.ToString(CultureInfo.InvariantCulture), s => { if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) col.Max = v; }, 5);
            min.Visibility = max.Visibility = UiKit.Vis(numeric);
            kind.SelectionChanged += (_, _) => min.Visibility = max.Visibility = UiKit.Vis(col.Kind is MockKind.Integer or MockKind.Decimal or MockKind.RowNumber);
            var note = new TextBlock { Text = c.Note ?? (c.Kind is MockKind.Values ? string.Join(", ", c.Values.Take(6)) : c.Kind == MockKind.Constant ? c.Constant : ""), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis }.Styled("Faint");
            g.Children.Add(note.At(0, 6));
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
        Icon = IconKind.FileCabinet;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override Brush? AccentBrush => ColorOf(Target.Profile);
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
        var path = await Dialogs.OpenFileAsync("Import file as large object");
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
        var path = await Dialogs.SaveFileAsync("Export large object", $"lo_{oid}.bin");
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
        this.Dyn(BackgroundProperty, "Bg0");
        uint? Current() => _grid.Source is ListGridSource s && _grid.CurrentRow >= 0 && _grid.CurrentRow < s.RowCount && uint.TryParse(s.RowAt(_grid.CurrentRow)[0], out var o) ? o : null;
        var bar = Ui.Toolbar(
            Ui.Tool(IconKind.Refresh, "Refresh", () => _ = _vm?.LoadAsync()),
            Ui.Tool(IconKind.FileImportOutline, "Import file…", () => _ = _vm?.ImportAsync()),
            Ui.Tool(IconKind.FileExportOutline, "Export…", () => { if (Current() is uint o) _ = _vm?.ExportAsync(o); }),
            Ui.Tool(IconKind.DeleteOutline, "Delete", () => { if (Current() is uint o) _ = _vm?.UnlinkAsync(o); }));
        var error = Ui.ErrorText(nameof(LargeObjectsViewModel.Error), new Thickness(10, 3, 10, 3));
        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(error);
        Content = Ui.TopFill(top, _grid);
        _grid.CellDoubleClicked += (_, _) => { if (Current() is uint o) _ = _vm?.ExportAsync(o); };
        DataContextChanged += (_, _) => Attach();
    }

    private void Attach()
    {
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
