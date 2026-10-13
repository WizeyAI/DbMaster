using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using Material.Icons;

namespace DbMaster.App.Tools;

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
        Icon = MaterialIconKind.Graph;
    }

    public override string? ConnectionId => Target.Profile.Id;
    public override IBrush? AccentBrush => ColorOf(Target.Profile);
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
public sealed class ErCanvas : Control
{
    public const double TableW = 236, HeaderH = 30, RowH = 21, Pad = 6;
    private ErModel? _model;
    private readonly Dictionary<uint, Rect> _boxes = new();
    private Vector _offset = new(30, 30);
    private double _zoom = 1;
    private Point? _panFrom;
    private (uint Oid, Vector Grab)? _dragging;
    private uint? _hover, _selected;
    public bool ShowTypes { get; set; } = true;
    public event Action<ErTable>? TableActivated;

    public ErCanvas() { ClipToBounds = true; Focusable = true; Avalonia.Automation.AutomationProperties.SetName(this, "Entity relationship diagram"); }

    public double Zoom => _zoom;

    public void SetModel(ErModel? model)
    {
        _model = model;
        _boxes.Clear();
        _selected = null;
        if (model != null) AutoLayout();
        InvalidateVisual();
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
                var t = _model.Tables.First(x => x.Oid == kv.Key);
                _boxes[t.Oid] = new Rect(col.Key * (TableW + 90), y, TableW, HeightOf(t));
                y += HeightOf(t) + 36;
            }
        }
        InvalidateVisual();
    }

    public Rect Extent => _boxes.Count == 0 ? default : _boxes.Values.Aggregate((a, b) => a.Union(b));

    public void Fit()
    {
        if (_boxes.Count == 0 || Bounds.Width < 10) return;
        var e = Extent;
        _zoom = Math.Clamp(Math.Min((Bounds.Width - 60) / e.Width, (Bounds.Height - 60) / e.Height), 0.15, 1.1);
        _offset = new Vector((Bounds.Width - e.Width * _zoom) / 2 - e.X * _zoom, (Bounds.Height - e.Height * _zoom) / 2 - e.Y * _zoom);
        InvalidateVisual();
    }

    public void ZoomBy(double f)
    {
        var c = new Point(Bounds.Width / 2, Bounds.Height / 2);
        var old = _zoom;
        _zoom = Math.Clamp(_zoom * f, 0.15, 3);
        _offset = new Vector(c.X - (c.X - _offset.X) * _zoom / old, c.Y - (c.Y - _offset.Y) * _zoom / old);
        InvalidateVisual();
    }

    private Point ToWorld(Point p) => new((p.X - _offset.X) / _zoom, (p.Y - _offset.Y) / _zoom);

    private uint? HitTable(Point screen)
    {
        var w = ToWorld(screen);
        foreach (var kv in _boxes.Reverse()) if (kv.Value.Contains(w)) return kv.Key;
        return null;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        var hit = HitTable(p);
        Focus();
        if (hit is uint oid)
        {
            _selected = oid;
            if (e.ClickCount == 2 && _model?.Tables.FirstOrDefault(t => t.Oid == oid) is { } t) { TableActivated?.Invoke(t); return; }
            _dragging = (oid, ToWorld(p) - _boxes[oid].TopLeft);
            // bring to front: a Dictionary reuses the freed slot, so the box is re-added after all the others
            var r = _boxes[oid];
            var others = _boxes.Where(kv => kv.Key != oid).ToList();
            _boxes.Clear();
            foreach (var kv in others) _boxes[kv.Key] = kv.Value;
            _boxes[oid] = r;
        }
        else { _selected = null; _panFrom = p; }
        e.Pointer.Capture(this);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var p = e.GetPosition(this);
        if (_dragging is { } d)
        {
            var w = ToWorld(p) - d.Grab;
            var r = _boxes[d.Oid];
            _boxes[d.Oid] = new Rect(Math.Round(w.X / 4) * 4, Math.Round(w.Y / 4) * 4, r.Width, r.Height);
            InvalidateVisual();
        }
        else if (_panFrom is { } f)
        {
            _offset += p - f;
            _panFrom = p;
            InvalidateVisual();
        }
        else
        {
            var h = HitTable(p);
            if (h != _hover) { _hover = h; InvalidateVisual(); }
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        _dragging = null;
        _panFrom = null;
        e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        var p = e.GetPosition(this);
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            var old = _zoom;
            _zoom = Math.Clamp(_zoom * (e.Delta.Y > 0 ? 1.12 : 1 / 1.12), 0.15, 3);
            _offset = new Vector(p.X - (p.X - _offset.X) * _zoom / old, p.Y - (p.Y - _offset.Y) * _zoom / old);
        }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift)) _offset += new Vector(e.Delta.Y * 50, 0);
        else _offset += new Vector(e.Delta.X * 50, e.Delta.Y * 50);
        InvalidateVisual();
        e.Handled = true;
    }

    // ------------------------------------------------------------------ geometry shared by screen, PNG and SVG

    private sealed record Edge(ErRelation Rel, Point From, Point To, bool Highlight, Point C1, Point C2);

    private List<Edge> Edges()
    {
        var list = new List<Edge>();
        if (_model == null) return list;
        var focus = _hover ?? _selected;
        foreach (var r in _model.Relations)
        {
            if (!_boxes.TryGetValue(r.FromTable, out var a) || !_boxes.TryGetValue(r.ToTable, out var b)) continue;
            var ft = _model.Tables.First(t => t.Oid == r.FromTable);
            var tt = _model.Tables.First(t => t.Oid == r.ToTable);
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
                var fromRight = b.Center.X > a.Center.X;
                from = new Point(fromRight ? a.Right : a.Left, fy);
                var toLeft = b.Center.X > a.Center.X;
                to = new Point(toLeft ? b.Left : b.Right, ty);
                var dx = Math.Max(40, Math.Abs(to.X - from.X) / 2);
                c1 = new Point(from.X + (fromRight ? dx : -dx), from.Y);
                c2 = new Point(to.X + (toLeft ? -dx : dx), to.Y);
            }
            list.Add(new Edge(r, from, to, focus is uint f && (r.FromTable == f || r.ToTable == f), c1, c2));
        }
        return list;
    }

    public override void Render(DrawingContext dc)
    {
        dc.FillRectangle(Ui.Res("Bg0"), new Rect(Bounds.Size));
        // dotted grid for orientation
        var dot = Ui.Res("BorderBrush");
        var step = 24 * _zoom;
        if (step > 8)
            for (double x = _offset.X % step; x < Bounds.Width; x += step)
                for (double y = _offset.Y % step; y < Bounds.Height; y += step)
                    dc.FillRectangle(dot, new Rect(x, y, 1.2, 1.2));
        if (_model == null) return;
        using (dc.PushTransform(Matrix.CreateScale(_zoom, _zoom) * Matrix.CreateTranslation(_offset.X, _offset.Y)))
            Draw(dc, interactive: true);
    }

    private void Draw(DrawingContext dc, bool interactive)
    {
        var accent = Ui.Res("Accent");
        var edgeBrush = Ui.Res("TextFaint");
        var focus = interactive ? _hover ?? _selected : null;
        foreach (var e in Edges().OrderBy(e => e.Highlight))
        {
            var pen = new Pen(e.Highlight ? accent : edgeBrush, e.Highlight ? 2 : 1.3);
            var g = new StreamGeometry();
            using (var ctx = g.Open()) { ctx.BeginFigure(e.From, false); ctx.CubicBezierTo(e.C1, e.C2, e.To); }
            dc.DrawGeometry(null, pen, g);
            // crow's foot at the referencing (many) side, bar at the referenced (one) side
            var dirF = e.C1.X >= e.From.X ? 1 : -1;
            dc.DrawLine(pen, new Point(e.From.X + dirF * 10, e.From.Y), new Point(e.From.X, e.From.Y - 6));
            dc.DrawLine(pen, new Point(e.From.X + dirF * 10, e.From.Y), new Point(e.From.X, e.From.Y + 6));
            var dirT = e.C2.X >= e.To.X ? 1 : -1;
            dc.DrawLine(pen, new Point(e.To.X + dirT * 7, e.To.Y - 6), new Point(e.To.X + dirT * 7, e.To.Y + 6));
        }
        var bg1 = Ui.Res("Bg1");
        var bg2 = Ui.Res("Bg2");
        var border = Ui.Res("BorderBrush");
        var text = Ui.Res("TextBrush");
        var dim = Ui.Res("TextDim");
        var faint = Ui.Res("TextFaint");
        var key = Icons.Brush("#E5A50A");
        var fk = Icons.Brush("#4F8CFF");
        foreach (var (oid, box) in _boxes)
        {
            var t = _model!.Tables.First(x => x.Oid == oid);
            var active = focus == oid;
            dc.DrawRectangle(bg1, new Pen(active ? accent : border, active ? 2 : 1), box, 6, 6);
            var head = new Rect(box.X, box.Y, box.Width, HeaderH);
            using (dc.PushClip(new RoundedRect(box, 6))) dc.FillRectangle(t.Kind is 'v' or 'm' ? bg2 : Ui.Res("AccentSoft"), head);
            dc.DrawLine(new Pen(border), head.BottomLeft, head.BottomRight);
            var icon = t.Kind switch { 'v' => "view", 'm' => "mat. view", 'p' => "partitioned", 'f' => "foreign", _ => null };
            dc.DrawText(T(t.Name, text, 13, true, box.Width - 20 - (icon != null ? 70 : 0)), new Point(box.X + 10, box.Y + 7));
            if (icon != null) { var it = T(icon, faint, 11); dc.DrawText(it, new Point(box.Right - it.Width - 10, box.Y + 9)); }
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                var y = box.Y + HeaderH + i * RowH + 2;
                if (c.IsPk) dc.DrawText(T("PK", key, 9.5, true), new Point(box.X + 8, y + 3.5));
                else if (c.IsFk) dc.DrawText(T("FK", fk, 9.5, true), new Point(box.X + 8, y + 3.5));
                var name = T(c.Name, c.IsPk ? text : c.NotNull ? text : dim, 12, c.IsPk, ShowTypes ? 120 : box.Width - 40);
                dc.DrawText(name, new Point(box.X + 30, y + 1.5));
                if (ShowTypes)
                {
                    var ty = T(c.Type, faint, 11.5, false, box.Width - 30 - 130);
                    dc.DrawText(ty, new Point(box.Right - ty.Width - 10, y + 2.5));
                }
            }
        }
    }

    private static FormattedText T(string s, IBrush b, double size, bool bold = false, double maxW = 0)
    {
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface(FontFamily.Default, FontStyle.Normal, bold ? FontWeight.SemiBold : FontWeight.Normal), size, b);
        if (maxW > 0) { ft.MaxTextWidth = maxW; ft.MaxLineCount = 1; ft.Trimming = TextTrimming.CharacterEllipsis; }
        return ft;
    }

    // ------------------------------------------------------------------ export

    public void ExportPng(string path, double scale = 2)
    {
        var e = Extent.Inflate(30);
        var size = new PixelSize((int)Math.Ceiling(e.Width * scale), (int)Math.Ceiling(e.Height * scale));
        using var bmp = new RenderTargetBitmap(size, new Vector(96 * scale, 96 * scale));
        using (var dc = bmp.CreateDrawingContext())
        {
            dc.FillRectangle(Ui.Res("Bg0"), new Rect(0, 0, e.Width, e.Height));
            using (dc.PushTransform(Matrix.CreateTranslation(-e.X, -e.Y))) Draw(dc, interactive: false);
        }
        bmp.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    public string ToSvg()
    {
        var e = Extent.Inflate(30);
        string C(string key) => Ui.Res(key) is ISolidColorBrush b ? $"#{b.Color.R:x2}{b.Color.G:x2}{b.Color.B:x2}" : "#888888";
        string X(string s) => System.Security.SecurityElement.Escape(s) ?? "";
        string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);
        var sb = new StringBuilder();
        sb.Append($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{F(e.X)} {F(e.Y)} {F(e.Width)} {F(e.Height)}\" width=\"{F(e.Width)}\" height=\"{F(e.Height)}\" font-family=\"Segoe UI, Inter, sans-serif\">\n");
        sb.Append($"<rect x=\"{F(e.X)}\" y=\"{F(e.Y)}\" width=\"{F(e.Width)}\" height=\"{F(e.Height)}\" fill=\"{C("Bg0")}\"/>\n");
        foreach (var ed in Edges())
            sb.Append($"<path d=\"M{F(ed.From.X)},{F(ed.From.Y)} C{F(ed.C1.X)},{F(ed.C1.Y)} {F(ed.C2.X)},{F(ed.C2.Y)} {F(ed.To.X)},{F(ed.To.Y)}\" fill=\"none\" stroke=\"{C("TextFaint")}\" stroke-width=\"1.3\"><title>{X(ed.Rel.Name)}</title></path>\n");
        foreach (var (oid, b) in _boxes)
        {
            var t = _model!.Tables.First(x => x.Oid == oid);
            sb.Append($"<g><rect x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(b.Height)}\" rx=\"6\" fill=\"{C("Bg1")}\" stroke=\"{C("BorderBrush")}\"/>\n");
            sb.Append($"<rect x=\"{F(b.X)}\" y=\"{F(b.Y)}\" width=\"{F(b.Width)}\" height=\"{F(HeaderH)}\" rx=\"6\" fill=\"{C("AccentSoft")}\"/>\n");
            sb.Append($"<text x=\"{F(b.X + 10)}\" y=\"{F(b.Y + 20)}\" font-size=\"13\" font-weight=\"600\" fill=\"{C("TextBrush")}\">{X(t.Schema)}.{X(t.Name)}</text>\n");
            for (int i = 0; i < t.Columns.Count; i++)
            {
                var c = t.Columns[i];
                var y = b.Y + HeaderH + i * RowH + 15;
                if (c.IsPk || c.IsFk) sb.Append($"<text x=\"{F(b.X + 8)}\" y=\"{F(y)}\" font-size=\"9.5\" font-weight=\"700\" fill=\"{(c.IsPk ? "#E5A50A" : "#4F8CFF")}\">{(c.IsPk ? "PK" : "FK")}</text>");
                sb.Append($"<text x=\"{F(b.X + 30)}\" y=\"{F(y)}\" font-size=\"12\" fill=\"{C("TextBrush")}\">{X(c.Name)}</text>");
                if (ShowTypes) sb.Append($"<text x=\"{F(b.Right - 10)}\" y=\"{F(y)}\" font-size=\"11.5\" text-anchor=\"end\" fill=\"{C("TextFaint")}\">{X(c.Type)}</text>");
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
    private readonly TextBlock _error = new() { Foreground = Icons.Brush("#F26B6B"), Margin = new Thickness(12, 4), TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = new() { Classes = { "faint" }, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0) };

    public ErDiagramView()
    {
        var views = new CheckBox { Content = new TextBlock { Text = "Views" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
        views.IsCheckedChanged += (_, _) => { if (_vm != null) _vm.IncludeViews = views.IsChecked == true; };
        var types = new CheckBox { Content = new TextBlock { Text = "Types" }, IsChecked = true, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0) };
        types.IsCheckedChanged += (_, _) => { _canvas.ShowTypes = types.IsChecked == true; _canvas.InvalidateVisual(); };
        _schema.SelectionChanged += (_, _) => { if (_vm != null && _schema.SelectedItem is string s && s != _vm.Schema) _vm.Schema = s; };
        _canvas.TableActivated += t => _ = _vm?.OpenTableAsync(t);
        _hint.Text = "Drag to arrange · Ctrl+wheel to zoom · double-click to open";

        var bar = Ui.Toolbar(
            Ui.Label("Schema"), _schema, views, types, Ui.Sep(),
            Ui.Tool(MaterialIconKind.Refresh, null, () => _ = _vm?.LoadAsync(), "Reload"),
            Ui.Tool(MaterialIconKind.AutoFix, "Auto layout", () => { _canvas.AutoLayout(); _canvas.Fit(); }),
            Ui.Tool(MaterialIconKind.FitToScreenOutline, "Fit", _canvas.Fit),
            Ui.Tool(MaterialIconKind.MagnifyPlusOutline, null, () => _canvas.ZoomBy(1.2), "Zoom in"),
            Ui.Tool(MaterialIconKind.MagnifyMinusOutline, null, () => _canvas.ZoomBy(1 / 1.2), "Zoom out"),
            Ui.Sep(),
            Ui.Tool(MaterialIconKind.Image, "PNG…", () => _ = ExportAsync(false)),
            Ui.Tool(MaterialIconKind.Svg, "SVG…", () => _ = ExportAsync(true)),
            _hint);
        var top = new StackPanel { Children = { bar, _error } };
        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(_canvas);
        Content = root;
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

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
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
        var list = vm.Schemas.Count > 0 ? vm.Schemas : new List<string> { vm.Schema };
        if (!list.Contains(vm.Schema)) list.Insert(0, vm.Schema);
        _schema.ItemsSource = list;
        _schema.SelectedItem = vm.Schema;
        _error.Text = vm.Error;
        _error.IsVisible = vm.Error != null;
        _canvas.SetModel(vm.Model);
        Avalonia.Threading.Dispatcher.UIThread.Post(_canvas.Fit, Avalonia.Threading.DispatcherPriority.Background);
    }
}
