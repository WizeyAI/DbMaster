using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.Core.Analysis;
using DbMaster.Core.Query;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Tools;

public sealed record PlanRun(int Number, DateTime At, bool Analyzed, ExplainPlan Plan)
{
    public override string ToString() => $"#{Number} · {At:HH:mm:ss} · {(Analyzed ? Ui.Ms(Plan.TotalMs) : $"cost {Plan.Root.TotalCost:N0}")}";
}

public sealed partial class ExplainDocumentViewModel : DocumentViewModel
{
    private readonly WeakReference<QueryDocumentViewModel>? _source;
    public DbTarget? Target { get; }
    public string Sql { get; }
    public ObservableCollection<PlanRun> Runs { get; } = new();

    [ObservableProperty] private PlanRun? _selectedRun;
    [ObservableProperty] private PlanRun? _compareRun;
    [ObservableProperty] private PlanNode? _selectedNode;
    [ObservableProperty] private string? _error;
    [ObservableProperty] private string _view = "Tree";

    public ExplainPlan? Plan => SelectedRun?.Plan;
    public static IReadOnlyList<string> Views { get; } = new[] { "Tree", "Graph", "Text", "JSON", "Compare" };

    public ExplainDocumentViewModel(QueryDocumentViewModel? source, DbTarget? target, string sql)
    {
        if (source != null) _source = new WeakReference<QueryDocumentViewModel>(source);
        Target = target;
        Sql = sql;
        Title = "Plan";
        Icon = IconKind.FileTree;
        Subtitle = sql.Length > 80 ? sql[..80].ReplaceLineEndings(" ") + "…" : sql.ReplaceLineEndings(" ");
    }

    public override string? StatusText => Plan == null ? null :
        Plan.Analyzed ? $"Execution {Ui.Ms(Plan.ExecutionMs ?? 0)} · planning {Ui.Ms(Plan.PlanningMs ?? 0)} · {Plan.Nodes.Count()} nodes" : $"Estimated cost {Plan.Root.TotalCost:N2} · {Plan.Nodes.Count()} nodes";

    partial void OnSelectedRunChanged(PlanRun? value)
    {
        SelectedNode = value?.Plan.Nodes.OrderByDescending(n => value.Plan.Analyzed ? n.ExclusiveMs : n.ExclusiveCost).FirstOrDefault();
        OnPropertyChanged(nameof(Plan));
        OnPropertyChanged(nameof(StatusText));
    }

    public void AddRun(string json, bool analyze)
    {
        var plan = ExplainPlan.Parse(json);
        var run = new PlanRun(Runs.Count + 1, DateTime.Now, plan.Analyzed, plan);
        Runs.Add(run);
        if (Runs.Count > 1) CompareRun = SelectedRun;
        SelectedRun = run;
        Error = null;
    }

    public async Task RunAsync(bool analyze)
    {
        IsBusy = true;
        try
        {
            string? json, err;
            if (_source != null && _source.TryGetTarget(out var q) && Main.Documents.Contains(q))
                (json, err) = await q.ExplainJsonAsync(Sql, analyze);
            else if (Target != null)
            {
                await using var s = new QuerySession(Target.Server, Target.Database);
                var sink = new CollectingSink();
                await Task.Run(() => s.ExecuteAsync($"EXPLAIN ({(analyze ? "ANALYZE, BUFFERS, VERBOSE, " : "VERBOSE, ")}FORMAT JSON) {Sql}", sink));
                var e = sink.Messages.FirstOrDefault(m => m.Level == MessageLevel.Error);
                json = sink.Results.FirstOrDefault()?.Rows.FirstOrDefault()?[0];
                err = e?.Text ?? (json == null ? "EXPLAIN returned no plan." : null);
            }
            else (json, err) = (null, "The query tab was closed and no connection is known.");
            if (json != null) AddRun(json, analyze); else Error = err;
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    /// <summary>Per-node comparison between the compare run (A) and the selected run (B), matched by tree position and node type.</summary>
    public ListGridSource CompareSource()
    {
        var cols = new[] { "Node", "A time", "B time", "Δ time", "A rows", "B rows", "A cost", "B cost" }
            .Select((c, i) => new GridColumn { Name = c, TypeName = i == 0 ? "text" : "numeric", TypeOid = i == 0 ? 25u : 1700u }).ToList();
        var rows = new List<string?[]>();
        if (SelectedRun is { } b && CompareRun is { } a && a != b)
        {
            var map = new Dictionary<string, PlanNode>();
            foreach (var n in a.Plan.Nodes) map.TryAdd(ExplainPlan.PathOf(n) + "|" + n.NodeType, n);
            string F(double? v) => v is double d ? d.ToString("0.###", CultureInfo.InvariantCulture) : "";
            rows.Add(new[] { "Total (execution)", F(a.Plan.ExecutionMs), F(b.Plan.ExecutionMs), F(b.Plan.ExecutionMs - a.Plan.ExecutionMs), "", "", F(a.Plan.Root.TotalCost), F(b.Plan.Root.TotalCost) });
            foreach (var n in b.Plan.Nodes)
            {
                map.TryGetValue(ExplainPlan.PathOf(n) + "|" + n.NodeType, out var m);
                var label = new string(' ', n.Depth * 2) + n.Title + (n.Target.Length > 0 ? " · " + n.Target : "");
                rows.Add(new[] { label, F(m?.ExclusiveMs), F(n.ExclusiveMs), m != null ? F(n.ExclusiveMs - m.ExclusiveMs) : "new", F(m?.ActualRows ?? m?.PlanRows), F(n.ActualRows ?? n.PlanRows), F(m?.TotalCost), F(n.TotalCost) });
            }
        }
        return new ListGridSource(cols, rows);
    }
}

/// <summary>Plan as an indented table: one row per node with a heat bar for its own (exclusive) share of the time.</summary>
public sealed class PlanTreeControl : FrameworkElement
{
    public const double RowH = 28;
    private List<PlanNode> _rows = new();
    private ExplainPlan? _plan;
    private PlanNode? _selected;
    private int _hover = -1;
    public event Action<PlanNode>? NodeSelected;

    private static readonly (string Name, double W)[] Cols = { ("Self", 118), ("Rows (actual / est.)", 170), ("Loops", 60), ("Node", 0) };

    public PlanTreeControl()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        VerticalAlignment = VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetName(this, "Query plan tree; use Up and Down to move between nodes");
        Loaded += (_, _) => { Appearance.Changed -= InvalidateVisual; Appearance.Changed += InvalidateVisual; InvalidateVisual(); };
        Unloaded += (_, _) => Appearance.Changed -= InvalidateVisual;
    }

    public void SetPlan(ExplainPlan? plan, PlanNode? selected)
    {
        _plan = plan;
        _rows = plan?.Nodes.ToList() ?? new();
        _selected = selected;
        _hover = -1;
        Height = (_rows.Count + 1) * RowH + 8;
        InvalidateVisual();
    }

    public void SetSelected(PlanNode? n) { _selected = n; InvalidateVisual(); }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var i = (int)(e.GetPosition(this).Y / RowH) - 1;
        if (i != _hover) { _hover = i; InvalidateVisual(); }
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        var i = (int)(e.GetPosition(this).Y / RowH) - 1;
        Focus();
        if (i >= 0 && i < _rows.Count) { _selected = _rows[i]; NodeSelected?.Invoke(_rows[i]); InvalidateVisual(); }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_rows.Count == 0) return;
        var i = _selected != null ? _rows.IndexOf(_selected) : -1;
        if (e.Key == Key.Down && i < _rows.Count - 1) i++;
        else if (e.Key == Key.Up && i > 0) i--;
        else return;
        _selected = _rows[i];
        NodeSelected?.Invoke(_selected);
        InvalidateVisual();
        BringIntoView(new Rect(0, (i + 1) * RowH, Math.Max(1, ActualWidth), RowH));
        e.Handled = true;
    }

    private FormattedText T(string s, Brush b, double size = 12.5, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Ui.Typeface(bold), size, b, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override void OnRender(DrawingContext dc)
    {
        var w = ActualWidth;
        var text = UiKit.Res("TextBrush");
        var dim = UiKit.Res("TextDim");
        var faint = UiKit.Res("TextFaint");
        var border = UiKit.Res("BorderBrush");
        var dark = Ui.IsDark;
        dc.DrawRectangle(UiKit.Res("Bg0"), null, new Rect(RenderSize));
        // header
        dc.DrawRectangle(UiKit.Res("Bg1"), null, new Rect(0, 0, w, RowH));
        double x = 10;
        foreach (var (name, cw) in Cols) { dc.DrawText(T(name, dim, 11.5, true), new Point(x, 7)); x += cw; }
        var guide = new Pen(border, 1);
        guide.Freeze();
        dc.DrawLine(guide, new Point(0, RowH - 0.5), new Point(w, RowH - 0.5));
        if (_plan == null) return;
        var analyzed = _plan.Analyzed;
        var warn = Icons.Brush("#F5B547");
        var selection = UiKit.Res("Selection");
        var hover = UiKit.Res("Hover");
        var track = UiKit.Res("Bg2");
        for (int i = 0; i < _rows.Count; i++)
        {
            var n = _rows[i];
            var y = (i + 1) * RowH;
            if (n == _selected) dc.DrawRectangle(selection, null, new Rect(0, y, w, RowH));
            else if (i == _hover) dc.DrawRectangle(hover, null, new Rect(0, y, w, RowH));
            // self share bar
            var pct = analyzed ? n.ExclusivePercent : n.CostPercent;
            var barW = 64.0;
            dc.DrawRoundedRectangle(track, null, new Rect(10, y + 9, barW, 10), 2, 2);
            if (pct > 0) dc.DrawRoundedRectangle(Ui.HeatBrush(pct, dark), null, new Rect(10, y + 9, Math.Max(2, barW * Math.Min(pct, 100) / 100), 10), 2, 2);
            dc.DrawText(T(analyzed ? (n.ExclusiveMs >= 1 ? $"{n.ExclusiveMs:0}ms" : $"{n.ExclusiveMs:0.0}ms") : $"{pct:0}%", pct >= 20 ? text : dim, 11.5, pct >= 20), new Point(10 + barW + 6, y + 6));
            // rows
            x = 10 + Cols[0].W;
            var rowsText = n.NeverExecuted ? "never executed" : n.ActualRows is double ar ? $"{Ui.Count(ar)} / {Ui.Count(n.PlanRows)}" : Ui.Count(n.PlanRows);
            dc.DrawText(T(rowsText, n.IsMisestimate ? warn : dim, 12), new Point(x, y + 6));
            if (n.IsMisestimate && n.RowsFactor is double f)
                dc.DrawText(T(f >= 1 ? $"{f:0}× under" : $"{1 / f:0}× over", warn, 11, true), new Point(x + 96, y + 7));
            x += Cols[1].W;
            dc.DrawText(T(n.NeverExecuted ? "0" : n.Loops.ToString("N0"), faint, 12), new Point(x, y + 6));
            x += Cols[2].W;
            // tree guides
            var indent = x + n.Depth * 18;
            for (var p = n.Parent; p != null; p = p.Parent)
            {
                var gx = x + p.Depth * 18 + 6;
                dc.DrawLine(guide, new Point(gx, y), new Point(gx, y + RowH));
            }
            if (n.Parent != null) dc.DrawLine(guide, new Point(indent - 12, y + RowH / 2), new Point(indent - 3, y + RowH / 2));
            var title = T(n.Title, n.NeverExecuted ? faint : text, 12.5, true);
            dc.DrawText(title, new Point(indent, y + 6));
            var tx = indent + title.Width + 8;
            if (n.Target.Length > 0)
            {
                var tt = T(n.Target, dim, 12);
                dc.DrawText(tt, new Point(tx, y + 6));
                tx += tt.Width + 8;
            }
            var cond = n.Details.FirstOrDefault(d => d.Key is "Index Cond" or "Hash Cond" or "Filter" or "Join Filter" or "Merge Cond" or "Sort Key" or "Group Key");
            if (cond.Key != null && tx < w - 40)
            {
                var s = $"{cond.Key}: {cond.Value}";
                var ct = T(s.Length > 160 ? s[..160] + "…" : s, faint, 11.5);
                dc.PushClip(new RectangleGeometry(new Rect(tx, y, Math.Max(0, w - tx - 8), RowH)));
                dc.DrawText(ct, new Point(tx, y + 7));
                dc.Pop();
            }
        }
    }
}

/// <summary>Plan as a top-down graph. Edge thickness follows the row count; drag to pan, Ctrl+wheel to zoom.</summary>
public sealed class PlanGraphControl : ZoomSurface
{
    private const double BoxW = 210, BoxH = 66, GapX = 26, GapY = 46;
    private ExplainPlan? _plan;
    private readonly Dictionary<PlanNode, Point> _pos = new();
    private PlanNode? _selected;
    private Point? _drag;
    public event Action<PlanNode>? NodeSelected;

    public PlanGraphControl()
    {
        SetView(new Vector(20, 20), 1);
        System.Windows.Automation.AutomationProperties.SetName(this, "Query plan graph");
    }

    public void SetPlan(ExplainPlan? plan, PlanNode? selected)
    {
        if (plan != _plan) SetView(new Vector(20, 20), 1);
        _plan = plan;
        _selected = selected;
        _pos.Clear();
        if (plan != null)
        {
            double next = 0;
            void Place(PlanNode n)
            {
                foreach (var c in n.Children) Place(c);
                var x = n.Children.Count == 0 ? next++ * (BoxW + GapX) : (_pos[n.Children[0]].X + _pos[n.Children[^1]].X) / 2;
                _pos[n] = new Point(x, n.Depth * (BoxH + GapY));
            }
            Place(plan.Root);
        }
        Redraw();
    }

    public void SetSelected(PlanNode? n) { _selected = n; Redraw(); }

    public void Fit()
    {
        if (_pos.Count == 0 || ActualWidth < 10) return;
        var maxX = _pos.Values.Max(p => p.X) + BoxW;
        var maxY = _pos.Values.Max(p => p.Y) + BoxH;
        var zoom = Math.Clamp(Math.Min((ActualWidth - 40) / maxX, (ActualHeight - 40) / maxY), 0.2, 1.5);
        SetView(new Vector((ActualWidth - maxX * zoom) / 2, 20), zoom);
    }

    private PlanNode? Hit(Point p)
    {
        var w = ToWorld(p);
        foreach (var kv in _pos)
            if (new Rect(kv.Value, new Size(BoxW, BoxH)).Contains(w)) return kv.Key;
        return null;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Left) return;
        var p = e.GetPosition(this);
        var n = Hit(p);
        if (n != null) { _selected = n; NodeSelected?.Invoke(n); Redraw(); }
        else { _drag = p; CaptureMouse(); }
        Focus();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is not { } d || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(this);
        Offset += p - d;
        _drag = p;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _drag = null;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var p = e.GetPosition(this);
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ZoomAround(p, Math.Clamp(Zoom * (e.Delta > 0 ? 1.15 : 1 / 1.15), 0.2, 2.5));
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) Offset += new Vector(e.Delta / 120.0 * 40, 0);
        else Offset += new Vector(0, e.Delta / 120.0 * 40);
        e.Handled = true;
    }

    private FormattedText T(string s, Brush b, double size, bool bold = false) =>
        new(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Ui.Typeface(bold), size, b, PixelsPerDip) { MaxTextWidth = BoxW - 18, MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    protected override void DrawContent(DrawingContext dc)
    {
        if (_plan == null) return;
        var dark = Ui.IsDark;
        var edge = UiKit.Res("TextFaint");
        var maxRows = Math.Max(1, _plan.Nodes.Max(n => (n.ActualRows ?? n.PlanRows) * Math.Max(1, n.Loops)));
        foreach (var n in _plan.Nodes)
        {
            var p = _pos[n];
            foreach (var c in n.Children)
            {
                var cp = _pos[c];
                var rows = (c.ActualRows ?? c.PlanRows) * Math.Max(1, c.Loops);
                var thick = 1 + 7 * Math.Log10(1 + rows) / Math.Log10(1 + maxRows);
                var from = new Point(cp.X + BoxW / 2, cp.Y);
                var to = new Point(p.X + BoxW / 2, p.Y + BoxH);
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(from, false, false);
                    ctx.BezierTo(new Point(from.X, from.Y - GapY / 2), new Point(to.X, to.Y + GapY / 2), to, true, false);
                }
                g.Freeze();
                var pen = new Pen(edge, double.IsFinite(thick) ? thick : 1) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                pen.Freeze();
                dc.DrawGeometry(null, pen, g);
            }
        }
        var text = UiKit.Res("TextBrush");
        var dim = UiKit.Res("TextDim");
        var bg1 = UiKit.Res("Bg1");
        var normal = FrozenPen(UiKit.Res("BorderBrush"), 1);
        var active = FrozenPen(UiKit.Res("Accent"), 2);
        var warn = Icons.Brush("#F5B547");
        foreach (var n in _plan.Nodes)
        {
            var p = _pos[n];
            var r = new Rect(p, new Size(BoxW, BoxH));
            var pct = _plan.Analyzed ? n.ExclusivePercent : n.CostPercent;
            dc.DrawRoundedRectangle(bg1, n == _selected ? active : normal, r, 6, 6);
            dc.DrawRoundedRectangle(Ui.HeatBrush(pct, dark), null, new Rect(p.X + 1, p.Y + 1, 6, BoxH - 2), 3, 3);
            dc.DrawText(T(n.Title, text, 12.5, true), new Point(p.X + 14, p.Y + 7));
            dc.DrawText(T(n.Target.Length > 0 ? n.Target : n.Details.FirstOrDefault().Value ?? "", dim, 11.5), new Point(p.X + 14, p.Y + 26));
            var stats = _plan.Analyzed
                ? $"{Ui.Ms(n.ExclusiveMs)} · {pct:0}% · {Ui.Count(n.ActualRows ?? 0)} rows"
                : $"cost {n.TotalCost:N0} · {Ui.Count(n.PlanRows)} rows";
            dc.DrawText(T(stats, n.IsMisestimate ? warn : dim, 11.5), new Point(p.X + 14, p.Y + 44));
        }
    }
}

public sealed class ExplainView : UserControl
{
    private ExplainDocumentViewModel? _vm;
    private readonly PlanTreeControl _tree = new();
    private readonly PlanGraphControl _graph = new();
    private readonly SqlEditor _text = new() { IsReadOnly = true };
    private readonly TextBox _json = new()
    {
        IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, BorderThickness = new Thickness(0),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };
    private readonly DataGridView _compare = new() { ShowTypesInHeader = false };
    private readonly StackPanel _tiles = new() { Orientation = Orientation.Horizontal };
    private readonly Stack _insights = new() { Spacing = 4 };
    private readonly Border _insightsCard;
    private readonly Stack _details = new() { Spacing = 2, Margin = new Thickness(10, 6, 10, 6) };
    private readonly ContentControl _main = new() { Focusable = false };
    private readonly ComboBox _runs = new() { MinWidth = 190 };
    private readonly ComboBox _compareWith = new() { MinWidth = 190 };
    private readonly TextBox _error = UiKit.SelectableText(null);
    private readonly ScrollViewer _treeScroll;
    private readonly ListBox _tabs;
    private bool _syncing;

    public ExplainView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        _json.SetResourceReference(FontFamilyProperty, "MonoFont");
        _json.SetResourceReference(BackgroundProperty, "Bg0");
        _error.Foreground = Icons.Brush("#F26B6B");
        _error.Margin = new Thickness(10, 4, 10, 4);
        _error.Visibility = Visibility.Collapsed;

        var tabs = _tabs = new ListBox { ItemsSource = ExplainDocumentViewModel.Views, SelectedIndex = 0 }.Styled("TabStripList");
        tabs.ItemTemplate = FuncTemplate.Create<string>(s => new TextBlock { Text = s, Margin = new Thickness(10, 3, 10, 4) });
        tabs.SelectionChanged += (_, _) => { if (!_syncing && _vm != null && tabs.SelectedItem is string s) _vm.View = s; };
        _runs.SelectionChanged += (_, _) => { if (!_syncing && _vm != null && _runs.SelectedItem is PlanRun r && r != _vm.SelectedRun) _vm.SelectedRun = r; };
        _compareWith.SelectionChanged += (_, _) => { if (!_syncing && _vm != null && _compareWith.SelectedItem is PlanRun r) { _vm.CompareRun = r; if (_vm.View == "Compare") ShowView(); } };

        var toolbar = Ui.Toolbar(
            Ui.Tool(IconKind.Play, "Explain", () => _ = _vm?.RunAsync(false), "Re-run EXPLAIN (estimates only)"),
            Ui.Tool(IconKind.Speedometer, "Analyze", () => _ = AnalyzeAsync(), "Re-run EXPLAIN ANALYZE (executes the statement)"),
            Ui.Sep(),
            Ui.Tool(IconKind.ContentCopy, "Copy text", () => { if (_vm?.Plan != null) _ = Dialogs.CopyTextAsync(_vm.Plan.ToText()); }),
            Ui.Tool(IconKind.CodeJson, "Copy JSON", () => { if (_vm?.Plan != null) _ = Dialogs.CopyTextAsync(_vm.Plan.Json); }),
            Ui.Tool(IconKind.ContentSave, "Save…", () => _ = SaveAsync()),
            Ui.Sep(),
            Ui.Label("Run"), _runs, Ui.Label("Compare with"), _compareWith,
            Ui.Sep(),
            Ui.Tool(IconKind.FitToScreenOutline, null, () => _graph.Fit(), "Fit graph"));

        var head = new DockPanel { Margin = new Thickness(10, 6, 10, 4) };
        var tabsHost = new Border { Child = tabs, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        head.Children.Add(tabsHost.Docked(Dock.Right));
        head.Children.Add(new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = _tiles, Focusable = false });

        var bulb = new AppIcon { Kind = IconKind.LightbulbOnOutline, Width = 18, Height = 18, Foreground = Icons.Brush("#F5B547"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
        var insightsBody = new DockPanel();
        insightsBody.Children.Add(bulb.Docked(Dock.Left));
        insightsBody.Children.Add(_insights);
        _insightsCard = new Border { Child = insightsBody, Visibility = Visibility.Collapsed }.Styled("Card");
        _insightsCard.Margin = new Thickness(10, 0, 10, 6);
        _insightsCard.Padding = new Thickness(10, 5, 10, 5);

        _treeScroll = new ScrollViewer { Content = _tree, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
        _tree.NodeSelected += n => { if (_vm != null) _vm.SelectedNode = n; };
        _graph.NodeSelected += n => { if (_vm != null) _vm.SelectedNode = n; };
        _text.FontSize = 12.5;

        var detailsHost = new Border
        {
            BorderThickness = new Thickness(1, 0, 0, 0),
            Child = new ScrollViewer { Content = _details, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false },
        }.Dyn(Border.BackgroundProperty, "Bg1").Dyn(Border.BorderBrushProperty, "BorderBrush");
        var body = Ui.Split(_main, detailsHost, true, "*,Auto,320");

        var top = new StackPanel();
        top.Children.Add(toolbar);
        top.Children.Add(_error);
        top.Children.Add(head);
        top.Children.Add(_insightsCard);
        Content = Ui.TopFill(top, body);
        DataContextChanged += (_, _) => Attach();
    }

    private async Task AnalyzeAsync()
    {
        if (_vm == null) return;
        var kind = DbMaster.Core.Sql.StatementClassifier.Classify(_vm.Sql).Kind;
        if (kind != DbMaster.Core.Sql.StatementKind.Query &&
            !await Dialogs.ConfirmAsync("EXPLAIN ANALYZE", "EXPLAIN ANALYZE executes the statement, including any data changes.", "Run anyway", danger: true))
            return;
        await _vm.RunAsync(true);
    }

    private async Task SaveAsync()
    {
        if (_vm?.Plan == null) return;
        var path = await Dialogs.SaveFileAsync("Save plan", "plan.json", ("JSON plan", new[] { "*.json" }), ("Text plan", new[] { "*.txt" }));
        if (path == null) return;
        try
        {
            await File.WriteAllTextAsync(path, path.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) ? _vm.Plan.ToText() : _vm.Plan.Json);
            Dialogs.Notify($"Plan saved to {Path.GetFileName(path)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Save plan", ex.Message); }
    }

    private void Attach()
    {
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as ExplainDocumentViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        _runs.ItemsSource = _vm.Runs;
        _compareWith.ItemsSource = _vm.Runs;
        Refresh();
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ExplainDocumentViewModel.SelectedRun): Refresh(); break;
            case nameof(ExplainDocumentViewModel.SelectedNode): _tree.SetSelected(_vm!.SelectedNode); _graph.SetSelected(_vm.SelectedNode); ShowDetails(); break;
            case nameof(ExplainDocumentViewModel.View):
                _syncing = true;
                try { _tabs.SelectedItem = _vm!.View; } finally { _syncing = false; }
                ShowView();
                break;
            case nameof(ExplainDocumentViewModel.Error): _error.Text = _vm!.Error ?? ""; _error.Visibility = UiKit.Vis(_vm.Error != null); break;
        }
    }

    private void Refresh()
    {
        var vm = _vm!;
        _error.Text = vm.Error ?? "";
        _error.Visibility = UiKit.Vis(vm.Error != null);
        _syncing = true;
        try
        {
            _runs.SelectedItem = vm.SelectedRun;
            _compareWith.SelectedItem = vm.CompareRun;
            _tabs.SelectedItem = vm.View;
        }
        finally { _syncing = false; }
        _compareWith.IsEnabled = vm.Runs.Count > 1;
        var plan = vm.Plan;
        _tree.SetPlan(plan, vm.SelectedNode);
        _graph.SetPlan(plan, vm.SelectedNode);
        _text.Text = plan?.ToText() ?? "";
        _json.Text = plan == null ? "" : PrettyJson(plan.Json);
        _tiles.Children.Clear();
        _insights.Children.Clear();
        if (plan != null)
        {
            var slow = plan.Nodes.OrderByDescending(n => plan.Analyzed ? n.ExclusiveMs : n.ExclusiveCost).First();
            if (plan.Analyzed)
            {
                _tiles.Children.Add(Ui.Tile("Execution", Ui.Ms(plan.ExecutionMs ?? 0)));
                _tiles.Children.Add(Ui.Tile("Planning", Ui.Ms(plan.PlanningMs ?? 0)));
                _tiles.Children.Add(Ui.Tile("Rows returned", Ui.Count(plan.Root.ActualRows ?? 0)));
                var hit = plan.Nodes.Sum(n => n.SharedHit);
                var read = plan.Nodes.Sum(n => n.SharedRead);
                _tiles.Children.Add(Ui.Tile("Buffers", $"{Ui.Count(hit + read)}", null, hit + read > 0 ? $"{100.0 * hit / (hit + read):0}% from cache" : null));
                _tiles.Children.Add(Ui.Tile("Slowest node", $"{slow.ExclusivePercent:0}%", Ui.HeatBrush(80, Ui.IsDark), slow.Title + (slow.Target.Length > 0 ? " · " + slow.Target : "")));
            }
            else
            {
                _tiles.Children.Add(Ui.Tile("Estimated cost", plan.Root.TotalCost.ToString("N2")));
                _tiles.Children.Add(Ui.Tile("Estimated rows", Ui.Count(plan.Root.PlanRows)));
                _tiles.Children.Add(Ui.Tile("Most expensive", $"{slow.CostPercent:0}%", null, slow.Title + (slow.Target.Length > 0 ? " · " + slow.Target : "")));
                _tiles.Children.Add(Ui.Tile("Mode", "Estimates", null, "Run Analyze for actual timings"));
            }
            foreach (var t in plan.Triggers) _tiles.Children.Add(Ui.Tile("Trigger " + t.Name, Ui.Ms(t.Time), null, $"{t.Calls:N0} calls"));
            foreach (var i in plan.Insights())
            {
                var line = UiKit.SelectableText(i);
                line.FontSize = 12.5;
                _insights.Children.Add(line);
            }
        }
        _insightsCard.Visibility = UiKit.Vis(_insights.Children.Count > 0);
        ShowView();
        ShowDetails();
    }

    private static string PrettyJson(string json)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            return System.Text.Json.JsonSerializer.Serialize(doc.RootElement, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }
        catch (System.Text.Json.JsonException) { return json; }
    }

    private void ShowView()
    {
        if (_vm == null) return;
        _main.Content = _vm.View switch
        {
            "Graph" => _graph,
            "Text" => _text,
            "JSON" => _json,
            "Compare" => CompareView(),
            _ => _treeScroll,
        };
        if (_vm.View == "Graph") UiThread.Post(_graph.Fit, DispatcherPriority.Background);
    }

    private FrameworkElement CompareView()
    {
        if (_vm!.Runs.Count < 2)
            return new TextBlock { Text = "Run Explain or Analyze again (for example after adding an index) to compare two runs node by node.", Margin = new Thickness(16), TextWrapping = TextWrapping.Wrap }.Styled("Dim");
        _compare.Source = _vm.CompareSource();
        return _compare;
    }

    private void ShowDetails()
    {
        _details.Children.Clear();
        var n = _vm?.SelectedNode;
        var plan = _vm?.Plan;
        if (n == null || plan == null)
        {
            _details.Children.Add(new TextBlock { Text = "Select a node to see its details.", TextWrapping = TextWrapping.Wrap }.Styled("Faint"));
            return;
        }
        _details.Children.Add(new TextBlock { Text = n.Title, TextWrapping = TextWrapping.Wrap }.Styled("H2"));
        if (n.Target.Length > 0)
        {
            var target = UiKit.SelectableText(n.Target);
            target.SetResourceReference(ForegroundProperty, "TextDim");
            target.Margin = new Thickness(0, 0, 0, 8);
            _details.Children.Add(target);
        }
        void Row(string k, string? v)
        {
            if (string.IsNullOrEmpty(v)) return;
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) }.Cols("120,*");
            g.Children.Add(new TextBlock { Text = k, FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top }.Styled("Faint"));
            var val = UiKit.SelectableText(v);
            val.FontSize = 12.5;
            g.Children.Add(val.At(0, 1));
            _details.Children.Add(g);
        }
        void Section(string title)
        {
            var t = new TextBlock { Text = title }.Styled("Section");
            t.Margin = new Thickness(0, 10, 0, 2);
            _details.Children.Add(t);
        }
        Section("Timing");
        if (plan.Analyzed)
        {
            Row("Self time", $"{Ui.Ms(n.ExclusiveMs)} ({n.ExclusivePercent:0.#}%)");
            Row("Total time", Ui.Ms(n.InclusiveMs));
            Row("Per loop", n.ActualTotal is double at ? $"{at:0.###} ms (first row {n.ActualStartup:0.###} ms)" : null);
            Row("Loops", n.Loops.ToString("N0"));
        }
        Row("Cost", $"{n.StartupCost:N2} .. {n.TotalCost:N2} (self {n.CostPercent:0.#}%)");
        Section("Rows");
        Row("Estimated", n.PlanRows.ToString("N0") + $" × {n.PlanWidth} bytes");
        Row("Actual", n.NeverExecuted ? "never executed" : n.ActualRows?.ToString("N0"));
        if (n.RowsFactor is double f && (f >= 1.5 || f <= 1 / 1.5)) Row("Estimate error", f >= 1 ? $"under-estimated ×{f:0.#}" : $"over-estimated ×{1 / f:0.#}");
        if (n.SharedHit + n.SharedRead + n.TempRead + n.TempWritten > 0)
        {
            Section("Buffers");
            Row("Shared hit", n.SharedHit > 0 ? $"{n.SharedHit:N0} ({n.SharedHit * 8 / 1024.0:N1} MB)" : null);
            Row("Shared read", n.SharedRead > 0 ? $"{n.SharedRead:N0} ({n.SharedRead * 8 / 1024.0:N1} MB)" : null);
            Row("Temp read", n.TempRead > 0 ? n.TempRead.ToString("N0") : null);
            Row("Temp written", n.TempWritten > 0 ? n.TempWritten.ToString("N0") : null);
        }
        if (n.WorkersPlanned != null) Row("Workers", $"{n.WorkersLaunched ?? 0} of {n.WorkersPlanned} launched");
        if (n.Details.Count > 0)
        {
            Section("Details");
            foreach (var d in n.Details) Row(d.Key, d.Value);
        }
    }
}
