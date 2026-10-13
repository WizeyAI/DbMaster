using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Tools;

public sealed partial class ErDiagramViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public List<string> Schemas { get; private set; } = new();
    public IReadOnlyCollection<uint>? Focus { get; }
    [ObservableProperty] private ErModel? _model;
    [ObservableProperty] private string _schema;
    [ObservableProperty] private bool _includeViews;
    [ObservableProperty] private bool _showTypes = true;
    [ObservableProperty] private string? _error;

    public ErDiagramViewModel(DbTarget target, string schema, IReadOnlyCollection<uint>? focus = null, string? focusName = null)
    {
        Target = target;
        _schema = schema;
        Focus = focus;
        Title = focusName != null ? $"ER · {focusName}" : $"ER · {schema}";
        Subtitle = target.Label;
        Icon = IconKind.Graph;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? StatusText => Model == null ? null : $"{Target.Label} · {Model.Tables.Count} tables · {Model.Relations.Count} relations";

    public async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        try
        {
            if (Schemas.Count == 0)
                Schemas = (await new CatalogService(Target.Server, Target.Database).ListSchemasAsync(false)).Select(s => s.Name).ToList();
            Model = await ErModel.LoadAsync(Target.Server, Target.Database, new[] { Schema }, Focus, IncludeViews);
            OnPropertyChanged(nameof(StatusText));
        }
        catch (Exception ex) { Error = ex.Message; }
        finally { IsBusy = false; }
    }

    partial void OnSchemaChanged(string value) => _ = LoadAsync();
    partial void OnIncludeViewsChanged(bool value) => _ = LoadAsync();

    public async Task OpenTableAsync(ErTable t)
    {
        var obj = await new CatalogService(Target.Server, Target.Database).ResolveRelationAsync(t.Oid);
        if (obj != null) await Main.OpenTableAsync(Target, obj);
    }
}

/// <summary>Custom-drawn entity relationship canvas. Drag a table to move it, drag the background to pan, wheel to zoom.</summary>
public sealed class ErCanvas : ZoomSurface
{
    public const double TableW = 236, HeaderH = 30, RowH = 21, Pad = 6;
    private ErModel? _model;
    private Dictionary<uint, ErTable> _tables = new();
    private readonly Dictionary<uint, Rect> _boxes = new();
    /// <summary>Each table's body (everything but its outer border) drawn once at the origin; moving a table only re-composes.</summary>
    private readonly Dictionary<uint, Drawing> _bodies = new();
    private Point? _panFrom;
    private (uint Oid, Vector Grab)? _dragging;
    private uint? _hover, _selected;
    private bool _showTypes = true;
    public event Action<ErTable>? TableActivated;

    public ErCanvas()
    {
        DotSpacing = 24;
        SetView(new Vector(30, 30), 1);
        System.Windows.Automation.AutomationProperties.SetName(this, "Entity relationship diagram");
    }

    public bool ShowTypes
    {
        get => _showTypes;
        set { if (_showTypes == value) return; _showTypes = value; _bodies.Clear(); Redraw(); }
    }

    public void SetModel(ErModel? model)
    {
        _model = model;
        _tables = model?.Tables.GroupBy(t => t.Oid).ToDictionary(g => g.Key, g => g.First()) ?? new();
        _boxes.Clear();
        _bodies.Clear();
        _selected = null;
        _hover = null;
        if (model != null) AutoLayout();
        Redraw();
    }

    public static double HeightOf(ErTable t) => HeaderH + Math.Max(1, t.Columns.Count) * RowH + Pad;

    public void AutoLayout()
    {
        if (_model == null) return;
        _boxes.Clear();
        var pos = _model.Layout();
        foreach (var col in pos.GroupBy(p => p.Value.col))
        {
            double y = 0;
            foreach (var kv in col.OrderBy(p => p.Value.row))
            {
                if (!_tables.TryGetValue(kv.Key, out var t)) continue;
                _boxes[t.Oid] = new Rect(col.Key * (TableW + 90), y, TableW, HeightOf(t));
                y += HeightOf(t) + 36;
            }
        }
        Redraw();
    }

    public Rect Extent
    {
        get
        {
            if (_boxes.Count == 0) return default;
            var r = Rect.Empty;
            foreach (var b in _boxes.Values) r.Union(b);
            return r;
        }
    }

    public void Fit()
    {
        if (_boxes.Count == 0 || ActualWidth < 10) return;
        var e = Extent;
        var zoom = Math.Clamp(Math.Min((ActualWidth - 60) / e.Width, (ActualHeight - 60) / e.Height), 0.15, 1.1);
        SetView(new Vector((ActualWidth - e.Width * zoom) / 2 - e.X * zoom, (ActualHeight - e.Height * zoom) / 2 - e.Y * zoom), zoom);
    }

    public void ZoomBy(double f) => ZoomAround(new Point(ActualWidth / 2, ActualHeight / 2), Math.Clamp(Zoom * f, 0.15, 3));

    private uint? HitTable(Point screen)
    {
        var w = ToWorld(screen);
        foreach (var kv in _boxes.Reverse()) if (kv.Value.Contains(w)) return kv.Key;
        return null;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.ChangedButton != MouseButton.Left) return;
        var p = e.GetPosition(this);
        var hit = HitTable(p);
        Focus();
        if (hit is uint oid)
        {
            _selected = oid;
            if (e.ClickCount == 2 && _tables.TryGetValue(oid, out var t)) { e.Handled = true; Redraw(); TableActivated?.Invoke(t); return; }
            _dragging = (oid, ToWorld(p) - _boxes[oid].TopLeft);
            // bring to front: a Dictionary reuses the freed slot, so the box is re-added after all the others
            var r = _boxes[oid];
            var others = _boxes.Where(kv => kv.Key != oid).ToList();
            _boxes.Clear();
            foreach (var kv in others) _boxes[kv.Key] = kv.Value;
            _boxes[oid] = r;
        }
        else { _selected = null; _panFrom = p; }
        CaptureMouse();
        e.Handled = true;
        Redraw();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_dragging is { } d && e.LeftButton == MouseButtonState.Pressed)
        {
            var w = ToWorld(p) - d.Grab;
            var r = _boxes[d.Oid];
            var next = new Rect(Math.Round(w.X / 4) * 4, Math.Round(w.Y / 4) * 4, r.Width, r.Height);
            if (next == r) return;
            _boxes[d.Oid] = next;
            Redraw();
        }
        else if (_panFrom is { } f && e.LeftButton == MouseButtonState.Pressed)
        {
            Offset += p - f;
            _panFrom = p;
        }
        else
        {
            var h = HitTable(p);
            if (h != _hover) { _hover = h; Redraw(); }
        }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (e.ChangedButton != MouseButton.Left) return;
        _dragging = null;
        _panFrom = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = null;
        _panFrom = null;
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover != null && _dragging == null) { _hover = null; Redraw(); }
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var p = e.GetPosition(this);
        var notches = e.Delta / 120.0;
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Control)) ZoomAround(p, Math.Clamp(Zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12), 0.15, 3));
        else if (mods.HasFlag(ModifierKeys.Shift)) Offset += new Vector(notches * 50, 0);
        else Offset += new Vector(0, notches * 50);
        e.Handled = true;
    }

    protected override void OnPaletteChanged() => _bodies.Clear();

    // ------------------------------------------------------------------ geometry shared by screen, PNG and SVG

    private sealed record Edge(ErRelation Rel, Point From, Point To, bool Highlight, Point C1, Point C2);

    private static Point Center(Rect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    private List<Edge> Edges(uint? focus)
    {
        var list = new List<Edge>();
        if (_model == null) return list;
        foreach (var r in _model.Relations)
        {
            if (!_boxes.TryGetValue(r.FromTable, out var a) || !_boxes.TryGetValue(r.ToTable, out var b)) continue;
            if (!_tables.TryGetValue(r.FromTable, out var ft) || !_tables.TryGetValue(r.ToTable, out var tt)) continue;
            double RowY(ErTable t, Rect box, string col) { var i = t.Columns.FindIndex(c => c.Name == col); return box.Y + HeaderH + Math.Max(0, i) * RowH + RowH / 2; }
            var fy = RowY(ft, a, r.FromColumns.FirstOrDefault() ?? "");
            var ty = RowY(tt, b, r.ToColumns.FirstOrDefault() ?? "");
            Point from, to, c1, c2;
            if (r.FromTable == r.ToTable)
            {
                from = new Point(a.Right, fy); to = new Point(a.Right, ty);
                c1 = new Point(a.Right + 50, fy); c2 = new Point(a.Right + 50, ty);
            }
            else
            {
                var right = Center(b).X > Center(a).X;
                from = new Point(right ? a.Right : a.Left, fy);
                to = new Point(right ? b.Left : b.Right, ty);
                var dx = Math.Max(40, Math.Abs(to.X - from.X) / 2);
                c1 = new Point(from.X + (right ? dx : -dx), from.Y);
                c2 = new Point(to.X + (right ? -dx : dx), to.Y);
            }
            list.Add(new Edge(r, from, to, focus is uint f && (r.FromTable == f || r.ToTable == f), c1, c2));
        }
        return list;
    }

    protected override void DrawContent(DrawingContext dc)
    {
        if (_model == null) return;
        Draw(dc, _hover ?? _selected);
    }

    private void Draw(DrawingContext dc, uint? focus)
    {
        var accent = UiKit.Res("Accent");
        var edgeBrush = UiKit.Res("TextFaint");
        var normal = FrozenPen(edgeBrush, 1.3);
        var strong = FrozenPen(accent, 2);
        foreach (var e in Edges(focus).OrderBy(e => e.Highlight))
        {
            var pen = e.Highlight ? strong : normal;
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                ctx.BeginFigure(e.From, false, false);
                ctx.BezierTo(e.C1, e.C2, e.To, true, false);
                // crow's foot at the referencing (many) side, bar at the referenced (one) side
                var dirF = e.C1.X >= e.From.X ? 1 : -1;
                ctx.BeginFigure(new Point(e.From.X, e.From.Y - 6), false, false);
                ctx.LineTo(new Point(e.From.X + dirF * 10, e.From.Y), true, false);
                ctx.LineTo(new Point(e.From.X, e.From.Y + 6), true, false);
                var dirT = e.C2.X >= e.To.X ? 1 : -1;
                ctx.BeginFigure(new Point(e.To.X + dirT * 7, e.To.Y - 6), false, false);
                ctx.LineTo(new Point(e.To.X + dirT * 7, e.To.Y + 6), true, false);
            }
            g.Freeze();
            dc.DrawGeometry(null, pen, g);
        }
        var borderPen = FrozenPen(UiKit.Res("BorderBrush"), 1);
        var activePen = FrozenPen(accent, 2);
        foreach (var (oid, box) in _boxes)
        {
            if (!_tables.TryGetValue(oid, out var t)) continue;
            dc.PushTransform(new TranslateTransform(box.X, box.Y));
            dc.DrawDrawing(Body(t));
            dc.Pop();
            dc.DrawRoundedRectangle(null, focus == oid ? activePen : borderPen, box, 6, 6);
        }
    }

    /// <summary>A table's background, header and column rows at the origin (cached until the palette or ShowTypes changes).</summary>
    private Drawing Body(ErTable t)
    {
        if (_bodies.TryGetValue(t.Oid, out var cached)) return cached;
        var box = new Rect(0, 0, TableW, HeightOf(t));
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var text = UiKit.Res("TextBrush");
            var dim = UiKit.Res("TextDim");
            var faint = UiKit.Res("TextFaint");
            var key = Icons.Brush("#E5A50A");
            var fk = Icons.Brush("#4F8CFF");
            dc.DrawRoundedRectangle(UiKit.Res("Bg1"), null, box, 6, 6);
            var head = new Rect(0, 0, box.Width, HeaderH);
            dc.PushClip(new RectangleGeometry(box, 6, 6));
            dc.DrawRectangle(t.Kind is 'v' or 'm' ? UiKit.Res("Bg2") : UiKit.Res("AccentSoft"), null, head);
            dc.Pop();
            dc.DrawLine(FrozenPen(UiKit.Res("BorderBrush"), 1), head.BottomLeft, head.BottomRight);
            var icon = t.Kind switch { 'v' => "view", 'm' => "mat. view", 'p' => "partitioned", 'f' => "foreign", _ => null };
            dc.DrawText(T(t.Name, text, 13, true, box.Width - 20 - (icon != null ? 70 : 0)), new Point(10, 7));
            if (icon != null) { var it = T(icon, faint, 11); dc.DrawText(it, new Point(box.Right - it.Width - 10, 9)); }
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                var y = HeaderH + i * RowH + 2;
                if (c.IsPk) dc.DrawText(T("PK", key, 9.5, true), new Point(8, y + 3.5));
                else if (c.IsFk) dc.DrawText(T("FK", fk, 9.5, true), new Point(8, y + 3.5));
                var name = T(c.Name, c.IsPk ? text : c.NotNull ? text : dim, 12, c.IsPk, _showTypes ? 120 : box.Width - 40);
                dc.DrawText(name, new Point(30, y + 1.5));
                if (_showTypes)
                {
                    var ty = T(c.Type, faint, 11.5, false, box.Width - 30 - 130);
                    dc.DrawText(ty, new Point(box.Right - ty.Width - 10, y + 2.5));
                }
            }
        }
        group.Freeze();
        _bodies[t.Oid] = group;
        return group;
    }

    private FormattedText T(string s, Brush b, double size, bool bold = false, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Ui.Typeface(bold), size, b, PixelsPerDip);
        if (maxW > 0) { ft.MaxTextWidth = Math.Max(1, maxW); ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
        return ft;
    }

    // ------------------------------------------------------------------ export

    public void ExportPng(string path, double scale = 2)
    {
        var e = Extent;
        e.Inflate(30, 30);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(UiKit.Res("Bg0"), null, new Rect(0, 0, e.Width, e.Height));
            dc.PushTransform(new TranslateTransform(-e.X, -e.Y));
            Draw(dc, null);
            dc.Pop();
        }
        var bmp = new RenderTargetBitmap((int)Math.Ceiling(e.Width * scale), (int)Math.Ceiling(e.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        bmp.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    public string ToSvg()
    {
        var e = Extent;
        e.Inflate(30, 30);
        string C(string key) => UiKit.Res(key) is SolidColorBrush b ? $"#{b.Color.R:x2}{b.Color.G:x2}{b.Color.B:x2}" : "#888888";
        string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{F(e.X)} {F(e.Y)} {F(e.Width)} {F(e.Height)}\" width=\"{F(e.Width)}\" height=\"{F(e.Height)}\" font-family=\"Segoe UI, Inter, sans-serif\">\n");
        sb.Append($"<rect x=\"{F(e.X)}\" y=\"{F(e.Y)}\" width=\"{F(e.Width)}\" height=\"{F(e.Height)}\" fill=\"{C("Bg0")}\"/>\n");
        foreach (var ed in Edges(null))
            sb.Append($"<path d=\"M{F(ed.From.X)},{F(ed.From.Y)} C{F(ed.C1.X)},{F(ed.C1.Y)} {F(ed.C2.X)},{F(ed.C2.Y)} {F(ed.To.X)},{F(ed.To.Y)}\" fill=\"none\" stroke=\"{C("TextFaint")}\" stroke-width=\"1.3\"><title>{X(ed.Rel.Name)}</title></path>\n");
        foreach (var (oid, b) in _boxes)
        {
            if (!_tables.TryGetValue(oid, out var t)) continue;
            sb.Append($"<g><rect x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(b.Height)}\" rx=\"6\" fill=\"{C("Bg1")}\" stroke=\"{C("BorderBrush")}\"/>\n");
            sb.Append($"<rect x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(HeaderH)}\" rx=\"6\" fill=\"{C("AccentSoft")}\"/>\n");
            sb.Append($"<text x=\"{F(b.X + 10)}\" y=\"{F(b.Y + 20)}\" font-size=\"13\" font-weight=\"600\" fill=\"{C("TextBrush")}\">{X(t.Schema)}.{X(t.Name)}</text>\n");
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                var y = b.Y + HeaderH + i * RowH + 15;
                if (c.IsPk || c.IsFk) sb.Append($"<text x=\"{F(b.X + 8)}\" y=\"{F(y)}\" font-size=\"9.5\" font-weight=\"700\" fill=\"{(c.IsPk ? "#E5A50A" : "#4F8CFF")}\">{(c.IsPk ? "PK" : "FK")}</text>");
                sb.Append($"<text x=\"{F(b.X + 30)}\" y=\"{F(y)}\" font-size=\"12\" fill=\"{C("TextBrush")}\">{X(c.Name)}</text>");
                if (_showTypes) sb.Append($"<text x=\"{F(b.Right - 10)}\" y=\"{F(y)}\" font-size=\"11.5\" text-anchor=\"end\" fill=\"{C("TextFaint")}\">{X(c.Type)}</text>");
                sb.Append('\n');
            }
            sb.Append("</g>\n");
        }
        return sb.Append("</svg>\n").ToString();
    }
}

public sealed class ErDiagramView : UserControl
{
    private readonly ErCanvas _canvas = new();
    private ErDiagramViewModel? _vm;
    private readonly ComboBox _schema = new() { MinWidth = 150 };
    private readonly TextBox _error = UiKit.SelectableText(null);
    private readonly TextBlock _hint = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) }.Styled("Faint");
    private bool _syncing;

    public ErDiagramView()
    {
        this.Dyn(BackgroundProperty, "Bg0");
        _error.Foreground = Icons.Brush("#F26B6B");
        _error.Margin = new Thickness(12, 4, 12, 4);
        _error.Visibility = Visibility.Collapsed;
        var views = new CheckBox { Content = "Views", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        views.OnToggled(on => { if (_vm != null) _vm.IncludeViews = on; });
        var types = new CheckBox { Content = "Types", IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
        types.OnToggled(on => _canvas.ShowTypes = on);
        _schema.SelectionChanged += (_, _) => { if (!_syncing && _vm != null && _schema.SelectedItem is string s && s != _vm.Schema) _vm.Schema = s; };
        _canvas.TableActivated += t => _ = _vm?.OpenTableAsync(t);
        _hint.Text = "Drag to arrange · Ctrl+wheel to zoom · double-click to open";

        var bar = Ui.Toolbar(
            Ui.Label("Schema"), _schema, views, types, Ui.Sep(),
            Ui.Tool(IconKind.Refresh, null, () => _ = _vm?.LoadAsync(), "Reload"),
            Ui.Tool(IconKind.AutoFix, "Auto layout", () => { _canvas.AutoLayout(); _canvas.Fit(); }),
            Ui.Tool(IconKind.FitToScreenOutline, "Fit", _canvas.Fit),
            Ui.Tool(IconKind.MagnifyPlusOutline, null, () => _canvas.ZoomBy(1.2), "Zoom in"),
            Ui.Tool(IconKind.MagnifyMinusOutline, null, () => _canvas.ZoomBy(1 / 1.2), "Zoom out"),
            Ui.Sep(),
            Ui.Tool(IconKind.Image, "PNG…", () => _ = ExportAsync(false)),
            Ui.Tool(IconKind.Svg, "SVG…", () => _ = ExportAsync(true)),
            _hint);
        var top = new StackPanel();
        top.Children.Add(bar);
        top.Children.Add(_error);
        Content = Ui.TopFill(top, _canvas);
        DataContextChanged += (_, _) => Attach();
    }

    private async Task ExportAsync(bool svg)
    {
        if (_vm?.Model == null) return;
        var name = $"{_vm.Target.Database}_{_vm.Schema}_er.{(svg ? "svg" : "png")}";
        var path = await Dialogs.SaveFileAsync("Export diagram", name, svg ? ("SVG image", new[] { "*.svg" }) : ("PNG image", new[] { "*.png" }));
        if (path == null) return;
        try
        {
            if (svg) await File.WriteAllTextAsync(path, _canvas.ToSvg()); else _canvas.ExportPng(path);
            Dialogs.Notify($"Diagram exported to {Path.GetFileName(path)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Export diagram", ex.Message); }
    }

    public ErCanvas Canvas => _canvas;

    private void Attach()
    {
        if (_vm != null) _vm.PropertyChanged -= OnVm;
        _vm = DataContext as ErDiagramViewModel;
        if (_vm == null) return;
        _vm.PropertyChanged += OnVm;
        Sync();
    }

    private void OnVm(object? s, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ErDiagramViewModel.Model) or nameof(ErDiagramViewModel.Error)) Sync();
    }

    private void Sync()
    {
        var vm = _vm!;
        var list = vm.Schemas.Count > 0 ? vm.Schemas.ToList() : new List<string> { vm.Schema };
        if (!list.Contains(vm.Schema)) list.Insert(0, vm.Schema);
        _syncing = true;
        try
        {
            _schema.ItemsSource = list;
            _schema.SelectedItem = vm.Schema;
        }
        finally { _syncing = false; }
        _error.Text = vm.Error ?? "";
        _error.Visibility = UiKit.Vis(vm.Error != null);
        _canvas.SetModel(vm.Model);
        UiThread.Post(_canvas.Fit, DispatcherPriority.Background);
    }
}
