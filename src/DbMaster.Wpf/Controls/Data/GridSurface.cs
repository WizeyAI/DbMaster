using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DbMaster.Core.Transfer;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Controls.Data;

/// <summary>
/// The drawing surface of <see cref="DataGridView"/>: one element that draws only the visible rows and columns.
/// The picture lives in a retained <see cref="DrawingGroup"/>; scrolling and selection changes redraw it once per
/// frame without a layout pass. Text is shaped once per (value, style, width) and cached as a frozen drawing.
/// </summary>
public sealed class GridSurface : FrameworkElement
{
    private readonly DataGridView _host;
    private double _h, _v;
    private int _anchorRow = -1, _anchorCol = -1, _focusRow = -1, _focusCol = -1;
    private bool _wholeRowSelect;
    private List<int>? _pickedCols; // non-adjacent columns picked with Ctrl+click, sorted
    private double[] _x = Array.Empty<double>(); // left edge (unscrolled) of each column
    private double _charW = 7;
    private bool _metricsValid;
    private Typeface _cellFace = null!, _cellItalic = null!, _headFace = null!;
    private readonly Dictionary<(string, int, int), TextEntry> _textCache = new();
    private Palette? _p;
    private double _dpi = 1, _pixelsPerDip = 1;

    // retained picture, redrawn at most once per frame
    private readonly DrawingGroup _backing = new();
    private bool _renderQueued;

    // child elements (the in-place editor)
    private readonly List<UIElement> _kids = new();

    // drag state
    private int _resizeCol = -1;
    private double _resizeStartX, _resizeStartW;
    private bool _dragSelecting;

    // editing
    private TextBox? _editor;
    private Grid? _editorHost;
    private Rect _editorRect;
    private int _editRow = -1, _editCol = -1;

    private static readonly Brush KeyBrush = Icons.Brush("#E5B53A");

    public GridSurface(DataGridView host)
    {
        _host = host;
        Focusable = true;
        ClipToBounds = true;
        FocusVisualStyle = null;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        RenderOptions.SetClearTypeHint(this, ClearTypeHint.Enabled);
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.None);
        Loaded += (_, _) =>
        {
            Appearance.Changed -= OnAppearanceChanged;
            Appearance.Changed += OnAppearanceChanged;
            ReadDpi();
        };
        Unloaded += (_, _) =>
        {
            Appearance.Changed -= OnAppearanceChanged;
            if (_renderQueued) { CompositionTarget.Rendering -= OnFrame; _renderQueued = false; }
        };
    }

    public double HOffset => _h;
    public double VOffset => _v;
    public int FocusRow => _focusRow;
    public int FocusCol => _focusCol;
    public bool IsEditing => _editor != null;
    public double RowHeight { get; private set; } = 24;
    public double HeaderHeight { get; private set; } = 38;
    public double GutterWidth { get; private set; } = 44;
    public double TotalColumnsWidth => _x.Length == 0 ? 0 : _x[^1];

    private IGridSource? Src => _host.Source;

    public (int r0, int c0, int r1, int c1) SelectionRect
    {
        get
        {
            if (_focusRow < 0 || Src == null) return (-1, -1, -1, -1);
            int c0 = Math.Min(_anchorCol, _focusCol), c1 = Math.Max(_anchorCol, _focusCol);
            if (_wholeRowSelect) { c0 = 0; c1 = Src.Columns.Count - 1; }
            else if (_pickedCols != null) { c0 = _pickedCols[0]; c1 = _pickedCols[^1]; }
            return (Math.Min(_anchorRow, _focusRow), c0, Math.Max(_anchorRow, _focusRow), c1);
        }
    }

    /// <summary>Selected columns in view order; not necessarily adjacent when picked with Ctrl+click.</summary>
    public IReadOnlyList<int> SelectedColumns
    {
        get
        {
            var s = SelectionRect;
            if (s.r0 < 0) return Array.Empty<int>();
            if (_pickedCols != null && !_wholeRowSelect) return _pickedCols.ToArray();
            return Enumerable.Range(s.c0, s.c1 - s.c0 + 1).ToArray();
        }
    }

    private bool ColSelected(int c) => _pickedCols == null || _wholeRowSelect || _pickedCols.BinarySearch(c) >= 0;

    /// <summary>
    /// Ctrl+click: adds the column to the selection, or removes it if already there. A header click selects
    /// whole columns; a cell click keeps the current rows, so "rows 3-10 of columns A and D" is two clicks.
    /// </summary>
    public void ToggleColumn(int c, bool allRows)
    {
        var src = Src;
        if (src == null || src.RowCount == 0 || c < 0 || c >= src.Columns.Count) return;
        var s = SelectionRect;
        if (_pickedCols == null)
        {
            bool keep = s.r0 >= 0 && !_wholeRowSelect && (!allRows || (s.r0 == 0 && s.r1 == src.RowCount - 1));
            _pickedCols = keep ? Enumerable.Range(s.c0, s.c1 - s.c0 + 1).ToList() : new List<int>();
            if (s.r0 < 0) _anchorRow = _focusRow = 0;
        }
        _wholeRowSelect = false;
        int i = _pickedCols.BinarySearch(c);
        if (i < 0) _pickedCols.Insert(~i, c);
        else if (_pickedCols.Count > 1) _pickedCols.RemoveAt(i);
        if (allRows) { _anchorRow = 0; _focusRow = src.RowCount - 1; }
        _anchorCol = _pickedCols[0];
        _focusCol = i < 0 ? c : _pickedCols[Math.Min(Math.Max(0, i), _pickedCols.Count - 1)];
        _host.RaiseCurrent(_focusRow, _focusCol);
        Invalidate();
    }

    // ------------------------------------------------------------------ redraw scheduling

    /// <summary>Redraws the grid before the next frame (several calls in one frame draw once; no layout pass).</summary>
    public void Invalidate()
    {
        if (_renderQueued) return;
        _renderQueued = true;
        CompositionTarget.Rendering += OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnFrame;
        _renderQueued = false;
        Redraw();
    }

    private void Redraw()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var dc = _backing.Open();
            RenderCore(dc);
        }
        finally { LastRenderMs = sw.Elapsed.TotalMilliseconds; }
    }

    protected override void OnRender(DrawingContext dc)
    {
        // first render and size changes: draw now; later changes only refill the retained drawing
        Redraw();
        dc.DrawDrawing(_backing);
    }

    private void OnAppearanceChanged()
    {
        _p = null;
        InvalidateMetrics();
    }

    private void ReadDpi()
    {
        var d = VisualTreeHelper.GetDpi(this);
        if (d.DpiScaleX <= 0 || (d.DpiScaleX == _dpi && d.PixelsPerDip == _pixelsPerDip)) return;
        _dpi = d.DpiScaleX;
        _pixelsPerDip = d.PixelsPerDip;
        _p = null; // pens are one device pixel wide
        _textCache.Clear();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ReadDpi();
        Invalidate();
    }

    // ------------------------------------------------------------------ metrics

    public void InvalidateMetrics()
    {
        _metricsValid = false;
        _textCache.Clear();
        EnsureMetrics(); // row height and gutter now, so the scroll bars the host updates next are right
        PositionEditor();
        Invalidate();
    }

    private void EnsureMetrics()
    {
        if (_metricsValid) return;
        ReadDpi();
        var family = TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        _cellFace = new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        _cellItalic = new Typeface(family, FontStyles.Italic, FontWeights.Normal, FontStretches.Normal);
        _headFace = new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
        var probe = new FormattedText("0000000000", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _cellFace, Math.Max(1, _host.CellFontSize),
            Brushes.Black, null, TextFormattingMode.Display, _pixelsPerDip);
        _charW = probe.WidthIncludingTrailingWhitespace / 10.0;
        RowHeight = Math.Round(_host.CellFontSize * (_host.Compact ? 1.55 : 1.8));
        HeaderHeight = _host.ShowTypesInHeader ? Math.Round(RowHeight * 1.55) : RowHeight + 4;
        _metricsValid = true;
        RecomputeGutter();
    }

    private void RecomputeGutter()
    {
        int n = Math.Max(1, Src?.RowCount ?? 0);
        int digits = (int)Math.Floor(Math.Log10(n)) + 1;
        GutterWidth = _host.ShowRowNumbers ? Math.Round(Math.Max(36, digits * _charW * 0.9 + 18)) : 0;
    }

    public void ResetForSource()
    {
        CancelEdit();
        _textCache.Clear();
        EnsureMetrics();
        RecomputeGutter();
        AutoSize(force: false);
        _h = _v = 0;
        _host.ScrollTo(0, 0);
        if (Src != null && Src.RowCount > 0 && Src.Columns.Count > 0) { _anchorRow = _focusRow = 0; _anchorCol = _focusCol = 0; }
        else { _anchorRow = _focusRow = _anchorCol = _focusCol = -1; }
        _wholeRowSelect = false;
        _pickedCols = null;
        Invalidate();
    }

    public void AutoSize(bool force)
    {
        var src = Src;
        if (src == null) { _x = Array.Empty<double>(); return; }
        EnsureMetrics();
        int sample = Math.Min(src.RowCount, 300);
        for (int c = 0; c < src.Columns.Count; c++)
        {
            var col = src.Columns[c];
            bool resample = !col.UserSized && col.SizedSample < 50 && sample > col.SizedSample;
            if (col.Width > 0 && !force && !resample) continue;
            col.SizedSample = sample;
            int maxLen = Math.Max(col.Name.Length + 3, _host.ShowTypesInHeader ? (int)(col.TypeName.Length * 0.85) : 0);
            for (int r = 0; r < sample; r++)
            {
                var v = src.GetCell(r, c);
                int len = v == null ? _host.NullText.Length : Math.Min(v.Length, 80);
                if (len > maxLen) maxLen = len;
            }
            col.Width = Math.Clamp(maxLen * _charW + 22, 56, 420);
        }
        RebuildX();
    }

    private void RebuildX()
    {
        var src = Src;
        if (src == null) { _x = Array.Empty<double>(); return; }
        _x = new double[src.Columns.Count + 1];
        // whole-DIP column edges keep the grid lines crisp
        for (int c = 0; c < src.Columns.Count; c++) _x[c + 1] = _x[c] + Math.Round(Math.Max(24, src.Columns[c].Width));
    }

    public void SetOffset(double h, double v)
    {
        if (h == _h && v == _v) return;
        _h = h;
        _v = v;
        PositionEditor();
        Invalidate();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        _host.UpdateScroll();
    }

    // ------------------------------------------------------------------ palette

    private sealed class Palette
    {
        public Brush Bg = null!, Header = null!, Stripe = null!, Line = null!, Text = null!, Dim = null!, Faint = null!,
            Null = null!, Number = null!, Sel = null!, SelBorder = null!, Accent = null!, Modified = null!, Inserted = null!, Deleted = null!, Danger = null!;
        public Pen LinePen = null!, FocusPen = null!, HeaderLinePen = null!;
    }

    private Brush B(string key, string fallback)
    {
        var c = TryFindResource(key) is Color col ? col : (Color)ColorConverter.ConvertFromString(fallback);
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private Pen P(Brush b, double thickness)
    {
        var p = new Pen(b, thickness);
        p.Freeze();
        return p;
    }

    private Palette GetPalette()
    {
        if (_p != null) return _p;
        var p = new Palette
        {
            Bg = B("Bg1Color", "#1B1E25"), Header = B("HeaderBgColor", "#1E2129"), Stripe = B("StripeColor", "#191C22"),
            Line = B("GridLineColor", "#252A33"), Text = B("TextColor", "#E5E8EE"), Dim = B("TextDimColor", "#9AA3B2"),
            Faint = B("TextFaintColor", "#6B7383"), Null = B("NullColor", "#5E6676"), Number = B("NumberColor", "#8FC1FF"),
            Sel = B("SelectionColor", "#24406D"), SelBorder = B("SelectionBorderColor", "#4F8CFF"), Accent = B("AccentColor", "#4F8CFF"),
            Modified = B("ModifiedColor", "#3A3418"), Inserted = B("InsertedColor", "#173826"), Deleted = B("DeletedColor", "#3D1D21"),
            Danger = B("DangerColor", "#F26B6B"),
        };
        double px = 1 / _dpi;
        p.LinePen = P(p.Line, px);
        p.HeaderLinePen = P(B("BorderColor", "#2C313C"), px);
        p.FocusPen = P(p.SelBorder, 2 * px);
        _textCache.Clear();
        _p = p;
        return p;
    }

    // ------------------------------------------------------------------ device-pixel snapping

    /// <summary>Rounds a coordinate to the nearest device pixel.</summary>
    private double Px(double v) => Math.Round(v * _dpi) / _dpi;

    private void Fill(DrawingContext dc, Brush b, double x, double y, double w, double h)
    {
        double x0 = Px(x), y0 = Px(y), x1 = Px(x + w), y1 = Px(y + h);
        if (x1 > x0 && y1 > y0) dc.DrawRectangle(b, null, new Rect(x0, y0, x1 - x0, y1 - y0));
    }

    /// <summary>A one-device-pixel horizontal line on the last pixel row above <paramref name="edge"/>.</summary>
    private void HLine(DrawingContext dc, Pen pen, double x0, double x1, double edge)
    {
        double y = Px(edge) - 0.5 / _dpi;
        dc.DrawLine(pen, new Point(Px(x0), y), new Point(Px(x1), y));
    }

    /// <summary>A one-device-pixel vertical line on the last pixel column left of <paramref name="edge"/>.</summary>
    private void VLine(DrawingContext dc, Pen pen, double edge, double y0, double y1)
    {
        double x = Px(edge) - 0.5 / _dpi;
        dc.DrawLine(pen, new Point(x, Px(y0)), new Point(x, Px(y1)));
    }

    private static void ClipTo(DrawingContext dc, double x, double y, double w, double h) =>
        dc.PushClip(new RectangleGeometry(new Rect(x, y, Math.Max(0, w), Math.Max(0, h))));

    // ------------------------------------------------------------------ text

    /// <summary>A shaped, trimmed piece of text, drawn once into a frozen drawing at the origin.</summary>
    private sealed class TextEntry(Drawing drawing, double width, double height)
    {
        public Drawing Drawing { get; } = drawing;
        public double Width { get; } = width;
        public double Height { get; } = height;
    }

    private TextEntry Text(string s, int style, double maxWidth, bool flatten = false)
    {
        // style: 0 normal, 1 dim, 2 null(italic), 3 number, 4 header, 5 header-type, 6 deleted
        int w = Math.Max(1, (int)maxWidth);
        // Pre-truncate long values: there is no point hashing or shaping 10k characters for a 200px cell.
        int maxChars = (int)(w / Math.Max(3, _charW * 0.55)) + 4;
        if (s.Length > maxChars) s = s[..maxChars];
        if (flatten) s = Flatten(s);
        var key = (s, style, w);
        if (_textCache.TryGetValue(key, out var te)) return te;
        if (_textCache.Count > 8000) _textCache.Clear();
        var p = _p!;
        Brush brush = style switch { 1 => p.Dim, 2 => p.Null, 3 => p.Number, 5 => p.Faint, 6 => p.Faint, _ => p.Text };
        var face = style switch { 2 => _cellItalic, 4 => _headFace, _ => _cellFace };
        double size = style == 5 ? _host.CellFontSize - 2 : _host.CellFontSize;
        var ft = new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, Math.Max(1, size), brush, null,
            TextFormattingMode.Display, _pixelsPerDip)
        {
            MaxTextWidth = w,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
        };
        if (style == 6) ft.SetTextDecorations(TextDecorations.Strikethrough);
        // FormattedText formats its lines again on every draw; the drawing keeps the glyph runs instead.
        var dg = new DrawingGroup();
        using (var c = dg.Open()) c.DrawText(ft, new Point(0, 0));
        dg.Freeze();
        te = new TextEntry(dg, ft.Width, ft.Height);
        _textCache[key] = te;
        return te;
    }

    private void DrawText(DrawingContext dc, TextEntry t, double x, double y)
    {
        var move = new TranslateTransform(Px(x), Px(y));
        move.Freeze();
        dc.PushTransform(move);
        dc.DrawDrawing(t.Drawing);
        dc.Pop();
    }

    private static string Flatten(string v)
    {
        if (v.IndexOfAny(new[] { '\n', '\r', '\t' }) < 0) return v;
        var s = v.Length > 400 ? v[..400] : v;
        return s.Replace("\r\n", " ⏎ ").Replace('\n', '⏎').Replace('\r', ' ').Replace('\t', ' ');
    }

    public double LastRenderMs { get; private set; }

    // ------------------------------------------------------------------ rendering

    private void RenderCore(DrawingContext dc)
    {
        EnsureMetrics();
        var p = GetPalette();
        double bw = ActualWidth, bh = ActualHeight;
        dc.DrawRectangle(p.Bg, null, new Rect(0, 0, bw, bh));
        var src = Src;
        if (src == null || src.Columns.Count == 0) return;
        if (_x.Length != src.Columns.Count + 1) { AutoSize(false); RecomputeGutter(); }

        int rowCount = src.RowCount;
        double rh = RowHeight, hh = HeaderHeight, gw = GutterWidth;
        int first = Math.Max(0, (int)(_v / rh));
        int visible = (int)Math.Ceiling(Math.Max(0, bh - hh) / rh) + 1;
        int last = Math.Min(rowCount - 1, first + visible);
        double yOff = Px(hh - (_v - first * rh));
        int frozen = Math.Clamp(_host.FrozenColumns, 0, src.Columns.Count);
        double frozenW = frozen > 0 ? _x[frozen] : 0;
        double xScroll = Px(gw - _h);
        var sel = SelectionRect;

        // Which scrolled columns are visible
        double viewLeft = _h + frozenW, viewRight = _h + (bw - gw);
        int cFirst = frozen, cLast = src.Columns.Count - 1;
        while (cFirst < src.Columns.Count && _x[cFirst + 1] <= viewLeft) cFirst++;
        while (cLast > cFirst && _x[cLast] >= viewRight) cLast--;

        // Body
        ClipTo(dc, gw, hh, bw - gw, bh - hh);
        for (int r = first; r <= last; r++)
        {
            double y = yOff + (r - first) * rh;
            var rowState = src.GetRowState(r);
            Brush? rowBg = rowState switch
            {
                CellState.Inserted => p.Inserted, CellState.Deleted => p.Deleted,
                _ => _host.AlternateRows && r % 2 == 1 ? p.Stripe : null,
            };
            if (rowBg != null) Fill(dc, rowBg, gw, y, bw - gw, rh);
            if (cFirst < src.Columns.Count) DrawCells(dc, src, r, y, cFirst, cLast, xScroll, sel, rowState, p);
            if (frozen > 0)
            {
                Fill(dc, rowBg ?? p.Bg, gw, y, frozenW, rh);
                DrawCells(dc, src, r, y, 0, frozen - 1, gw, sel, rowState, p);
            }
            HLine(dc, p.LinePen, gw, bw, y + rh);
        }
        // Vertical lines
        double bodyBottom = Math.Min(bh, yOff + (last - first + 1) * rh);
        if (bodyBottom > hh)
        {
            for (int c = cFirst; c <= cLast && c < src.Columns.Count; c++)
            {
                double x = xScroll + _x[c + 1];
                if (x > gw + frozenW) VLine(dc, p.LinePen, x, hh, bodyBottom);
            }
            for (int c = 0; c < frozen; c++)
                VLine(dc, c == frozen - 1 ? p.HeaderLinePen : p.LinePen, gw + _x[c + 1], hh, bodyBottom);
        }
        // Focus cell
        if (_focusRow >= first && _focusRow <= last && _focusCol >= 0 && _focusCol < src.Columns.Count && _editor == null)
        {
            double fx = Px(_focusCol < frozen ? gw + _x[_focusCol] : xScroll + _x[_focusCol]);
            double fy = Px(yOff + (_focusRow - first) * rh);
            double fw = Px(fx + _x[_focusCol + 1] - _x[_focusCol]) - fx, fh = Px(fy + rh) - fy;
            double px = 1 / _dpi;
            if (fw > 2 * px && fh > 2 * px) dc.DrawRectangle(null, p.FocusPen, new Rect(fx + px, fy + px, fw - 2 * px, fh - 2 * px));
        }
        dc.Pop();

        // Header
        Fill(dc, p.Header, 0, 0, bw, hh);
        ClipTo(dc, gw + frozenW, 0, bw - gw - frozenW, hh);
        for (int c = cFirst; c <= cLast && c < src.Columns.Count; c++) DrawHeader(dc, src.Columns[c], c, xScroll + _x[c], p, sel);
        dc.Pop();
        if (frozen > 0)
        {
            ClipTo(dc, gw, 0, frozenW, hh);
            for (int c = 0; c < frozen; c++) DrawHeader(dc, src.Columns[c], c, gw + _x[c], p, sel);
            dc.Pop();
        }
        HLine(dc, p.HeaderLinePen, 0, bw, hh);

        // Gutter (row numbers)
        if (gw > 0)
        {
            Fill(dc, p.Header, 0, hh, gw, bh - hh);
            ClipTo(dc, 0, hh, gw, bh - hh);
            for (int r = first; r <= last; r++)
            {
                double y = yOff + (r - first) * rh;
                bool inSel = sel.r0 >= 0 && r >= sel.r0 && r <= sel.r1;
                if (inSel) Fill(dc, p.Sel, 0, y, gw, rh);
                var rs = src.GetRowState(r);
                var label = rs == CellState.Inserted ? "+" : (r + 1).ToString(CultureInfo.InvariantCulture);
                var ft = Text(label, rs == CellState.Inserted ? 3 : 1, gw - 8);
                DrawText(dc, ft, gw - 6 - ft.Width, y + (rh - ft.Height) / 2);
            }
            dc.Pop();
            VLine(dc, p.HeaderLinePen, gw, 0, bh);
        }
    }

    private void DrawCells(DrawingContext dc, IGridSource src, int r, double y, int c0, int c1, double xBase, (int r0, int c0, int r1, int c1) sel, CellState rowState, Palette p)
    {
        double rh = RowHeight;
        for (int c = c0; c <= c1; c++)
        {
            double x = xBase + _x[c];
            double w = _x[c + 1] - _x[c];
            var col = src.Columns[c];
            bool selected = sel.r0 >= 0 && r >= sel.r0 && r <= sel.r1 && c >= sel.c0 && c <= sel.c1 && ColSelected(c);
            var st = rowState == CellState.Normal ? src.GetCellState(r, c) : rowState;
            if (selected) Fill(dc, p.Sel, x, y, w, rh);
            else if (st == CellState.Modified) Fill(dc, p.Modified, x, y, w, rh);
            else if (st == CellState.Error) Fill(dc, p.Deleted, x, y, w, rh);

            double maxW = w - 12;
            if (maxW < 4) continue;
            var v = src.GetCell(r, c);
            TextEntry ft;
            bool right = false;
            if (v == null) ft = Text(_host.NullText, 2, maxW);
            else if (col.IsBoolean) ft = Text(v is "t" or "true" ? "true" : v is "f" or "false" ? "false" : v, 3, maxW);
            else if (col.IsNumeric) { ft = Text(v, rowState == CellState.Deleted ? 6 : 3, maxW); right = true; }
            else ft = Text(v, rowState == CellState.Deleted ? 6 : 0, maxW, flatten: true);
            double tx = right ? x + w - 6 - ft.Width : x + 6;
            DrawText(dc, ft, tx, y + (rh - ft.Height) / 2);
        }
    }

    private void DrawHeader(DrawingContext dc, GridColumn col, int c, double x, Palette p, (int r0, int c0, int r1, int c1) sel)
    {
        double w = _x[c + 1] - _x[c];
        double hh = HeaderHeight;
        bool types = _host.ShowTypesInHeader;
        if (sel.r0 >= 0 && c >= sel.c0 && c <= sel.c1 && ColSelected(c)) Fill(dc, p.Sel, x, 0, w, hh);
        double left = x + 8;
        if (col.IsKey || col.IsForeignKey)
        {
            dc.DrawEllipse(col.IsKey ? KeyBrush : p.Accent, null, new Point(left + 3, types ? hh * 0.36 : hh / 2), 3, 3);
            left += 10;
        }
        double sortW = col.Sort != 0 ? 14 : 0;
        var name = Text(col.Name, 4, Math.Max(4, w - (left - x) - 8 - sortW));
        if (types)
        {
            DrawText(dc, name, left, hh * 0.36 - name.Height / 2);
            var type = Text(col.TypeName, 5, Math.Max(4, w - (left - x) - 8));
            DrawText(dc, type, left, hh * 0.72 - type.Height / 2);
        }
        else DrawText(dc, name, left, (hh - name.Height) / 2);
        if (col.Sort != 0)
        {
            double sx = x + w - 14, sy = types ? hh * 0.36 : hh / 2;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                if (col.Sort > 0) { g.BeginFigure(new Point(sx, sy + 2.5), true, true); g.LineTo(new Point(sx + 7, sy + 2.5), false, false); g.LineTo(new Point(sx + 3.5, sy - 2.5), false, false); }
                else { g.BeginFigure(new Point(sx, sy - 2.5), true, true); g.LineTo(new Point(sx + 7, sy - 2.5), false, false); g.LineTo(new Point(sx + 3.5, sy + 2.5), false, false); }
            }
            geo.Freeze();
            dc.DrawGeometry(p.Accent, null, geo);
        }
        VLine(dc, p.HeaderLinePen, x + w, 4, hh - 4);
    }

    // ------------------------------------------------------------------ hit testing

    private int ColumnAt(double px, out double colLeftOnScreen)
    {
        colLeftOnScreen = 0;
        var src = Src;
        if (src == null || px < GutterWidth || _x.Length != src.Columns.Count + 1) return -1;
        int frozen = Math.Clamp(_host.FrozenColumns, 0, src.Columns.Count);
        double fx = px - GutterWidth;
        if (frozen > 0 && fx < _x[frozen])
        {
            for (int c = 0; c < frozen; c++)
                if (fx < _x[c + 1]) { colLeftOnScreen = GutterWidth + _x[c]; return c; }
        }
        double ax = fx + _h;
        for (int c = frozen; c < src.Columns.Count; c++)
            if (ax < _x[c + 1]) { colLeftOnScreen = GutterWidth - _h + _x[c]; return c; }
        return -1;
    }

    private int RowAt(double py)
    {
        if (py < HeaderHeight || Src == null) return -1;
        int r = (int)((py - HeaderHeight + _v) / RowHeight);
        return r < Src.RowCount ? r : -1;
    }

    private int ResizeHandleAt(Point pt)
    {
        if (pt.Y > HeaderHeight || Src == null) return -1;
        int c = ColumnAt(pt.X, out var left);
        if (c < 0) return -1;
        double right = left + (_x[c + 1] - _x[c]);
        if (Math.Abs(pt.X - right) <= 4) return c;
        if (Math.Abs(pt.X - left) <= 4 && c > 0) return c - 1;
        return -1;
    }

    /// <summary>True for input that started in the in-place editor (it bubbles up through this element).</summary>
    private bool FromEditor(object source) =>
        _editorHost != null && source is DependencyObject d && (d == _editorHost || (d is Visual v && _editorHost.IsAncestorOf(v)));

    // ------------------------------------------------------------------ input

    private static bool CtrlDown(ModifierKeys m) => (m & (ModifierKeys.Control | ModifierKeys.Windows)) != 0;

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (FromEditor(e.OriginalSource)) return;
        var pt = e.GetPosition(this);
        if (_resizeCol >= 0 && Src != null && _resizeCol < Src.Columns.Count)
        {
            Src.Columns[_resizeCol].Width = Math.Max(30, _resizeStartW + (pt.X - _resizeStartX));
            Src.Columns[_resizeCol].UserSized = true;
            RebuildX();
            _host.UpdateScroll();
            PositionEditor();
            Invalidate();
            return;
        }
        if (_dragSelecting && e.LeftButton == MouseButtonState.Pressed)
        {
            int r = RowAt(Math.Clamp(pt.Y, HeaderHeight + 1, Math.Max(HeaderHeight + 1, ActualHeight - 1)));
            int c = _wholeRowSelect ? _focusCol : ColumnAt(Math.Clamp(pt.X, GutterWidth + 1, Math.Max(GutterWidth + 1, ActualWidth - 1)), out _);
            if (r >= 0 && c >= 0 && (r != _focusRow || c != _focusCol))
            {
                _focusRow = r; _focusCol = c;
                EnsureVisible(r, c);
                Invalidate();
            }
            return;
        }
        Cursor = ResizeHandleAt(pt) >= 0 ? Cursors.SizeWE : null;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        if (FromEditor(e.OriginalSource)) return;
        var src = Src;
        if (src == null) return;
        var pt = e.GetPosition(this);
        bool leftBtn = e.ChangedButton == MouseButton.Left, rightBtn = e.ChangedButton == MouseButton.Right;
        var mods = Keyboard.Modifiers;
        if (_editor != null) CommitEdit();
        Focus();
        e.Handled = true;

        int rh = ResizeHandleAt(pt);
        if (rh >= 0 && leftBtn)
        {
            if (e.ClickCount == 2) { AutoSizeColumn(rh); return; }
            _resizeCol = rh;
            _resizeStartX = pt.X;
            _resizeStartW = src.Columns[rh].Width;
            CaptureMouse();
            return;
        }

        if (pt.Y < HeaderHeight)
        {
            int c = ColumnAt(pt.X, out _);
            if (c >= 0 && leftBtn)
            {
                if (CtrlDown(mods)) ToggleColumn(c, allRows: true); // whole columns, adjacent or not
                else _host.RaiseHeaderClicked(c, mods);
            }
            else if (pt.X < GutterWidth && leftBtn) SelectAllCells();
            return;
        }

        int r = RowAt(pt.Y);
        if (r < 0) return;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool ctrlKey = CtrlDown(mods);
        if (pt.X < GutterWidth)
        {
            _pickedCols = null;
            var s = SelectionRect;
            if (!(rightBtn && s.r0 <= r && r <= s.r1 && _wholeRowSelect))
            {
                _wholeRowSelect = true;
                if (!shift) { _anchorRow = r; _anchorCol = 0; }
                _focusRow = r;
                _focusCol = Math.Max(0, _focusCol);
            }
            _dragSelecting = leftBtn;
        }
        else
        {
            int c = ColumnAt(pt.X, out _);
            if (c < 0) return;
            var s = SelectionRect;
            bool insideSel = s.r0 >= 0 && r >= s.r0 && r <= s.r1 && c >= s.c0 && c <= s.c1 && ColSelected(c);
            if (rightBtn && insideSel) { /* keep selection for context menu */ }
            else if (ctrlKey && leftBtn) { ToggleColumn(c, allRows: false); return; }
            else
            {
                _wholeRowSelect = false;
                _pickedCols = null;
                if (!shift) { _anchorRow = r; _anchorCol = c; }
                _focusRow = r; _focusCol = c;
                if (e.ClickCount == 2 && leftBtn)
                {
                    Invalidate();
                    _host.RaiseDoubleClick(r, c);
                    return;
                }
                _dragSelecting = leftBtn;
            }
        }
        if (_dragSelecting) CaptureMouse();
        _host.RaiseCurrent(_focusRow, _focusCol);
        Invalidate();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        if (FromEditor(e.OriginalSource)) return;
        if (_resizeCol >= 0 || _dragSelecting)
        {
            _resizeCol = -1;
            _dragSelecting = false;
            ReleaseMouseCapture();
            _host.RaiseCurrent(_focusRow, _focusCol);
        }
        if (e.ChangedButton == MouseButton.Right)
        {
            OpenContextMenu(e.GetPosition(this));
            e.Handled = true; // no other context menu for this click
        }
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _resizeCol = -1;
        _dragSelecting = false;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (e.Handled) return;
        double dy = e.Delta / 120.0, dx = 0; // 120 per notch
        if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) { dx = dy; dy = 0; }
        _host.ScrollTo(_h - dx * 60, _v - dy * RowHeight * 3);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var src = Src;
        if (src == null || src.Columns.Count == 0 || e.Handled) return;
        if (_editor != null) return;
        // Alt+key arrives as Key.System; only Alt+Down is ours (Alt+F4 and menu keys must pass through)
        if (e.Key == Key.System)
        {
            if (e.SystemKey == Key.Down) { ShowValueHelper(); e.Handled = true; }
            else if (e.SystemKey == Key.F10 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0) { OpenContextMenuAtFocus(); e.Handled = true; }
            return;
        }
        var mods = Keyboard.Modifiers;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        bool ctrl = CtrlDown(mods);
        int rows = src.RowCount, cols = src.Columns.Count;
        int page = Math.Max(1, (int)((ActualHeight - HeaderHeight) / RowHeight) - 1);
        int r = Math.Max(0, _focusRow), c = Math.Max(0, _focusCol);

        switch (e.Key)
        {
            case Key.Up: r = ctrl ? 0 : r - 1; break;
            case Key.Down: r = ctrl ? rows - 1 : r + 1; break;
            case Key.Left: c = ctrl ? 0 : c - 1; break;
            case Key.Right: c = ctrl ? cols - 1 : c + 1; break;
            case Key.PageUp: r -= page; break;
            case Key.PageDown: r += page; break;
            case Key.Home: if (ctrl) r = 0; c = 0; break;
            case Key.End: if (ctrl) r = rows - 1; c = cols - 1; break;
            case Key.Tab when !ctrl: c = shift ? c - 1 : c + 1; shift = false; break; // Ctrl+Tab switches documents
            case Key.A when ctrl: SelectAllCells(); e.Handled = true; return;
            case Key.F4:
                ShowValueHelper();
                e.Handled = true;
                return;
            case Key.Apps:
                OpenContextMenuAtFocus();
                e.Handled = true;
                return;
            case Key.C when ctrl:
                _ = _host.CopyAsync(TextFormat.Tsv, headers: shift, wholeRows: _wholeRowSelect);
                e.Handled = true;
                return;
            case Key.Enter or Key.F2 when !src.IsReadOnly && !ctrl:
                BeginEdit(null);
                e.Handled = true;
                return;
            case Key.Delete when !src.IsReadOnly:
                _host.RaiseDelete();
                e.Handled = true;
                return;
            case Key.Insert when !src.IsReadOnly:
                _host.RaiseInsert();
                e.Handled = true;
                return;
            case Key.Enter when src.IsReadOnly:
                _host.RaiseDoubleClick(r, c);
                e.Handled = true;
                return;
            default:
                return;
        }
        e.Handled = true;
        if (rows == 0) return;
        r = Math.Clamp(r, 0, rows - 1);
        c = Math.Clamp(c, 0, cols - 1);
        _pickedCols = null;
        if (shift) { _focusRow = r; _focusCol = c; }
        else { _anchorRow = _focusRow = r; _anchorCol = _focusCol = c; _wholeRowSelect = false; }
        EnsureVisible(r, c);
        _host.RaiseCurrent(r, c);
        Invalidate();
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        base.OnTextInput(e);
        var src = Src;
        if (e.Handled || src == null || src.IsReadOnly || _editor != null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        BeginEdit(e.Text);
        e.Handled = true;
    }

    public void Select(int row, int col, bool extend, bool scroll)
    {
        var src = Src;
        if (src == null || src.RowCount == 0 || src.Columns.Count == 0) return;
        row = Math.Clamp(row, 0, src.RowCount - 1);
        col = Math.Clamp(col, 0, src.Columns.Count - 1);
        if (!extend) { _anchorRow = row; _anchorCol = col; _wholeRowSelect = false; }
        _pickedCols = null;
        _focusRow = row; _focusCol = col;
        if (scroll) EnsureVisible(row, col);
        _host.RaiseCurrent(row, col);
        Invalidate();
    }

    public void SelectAllCells()
    {
        var src = Src;
        if (src == null || src.RowCount == 0 || src.Columns.Count == 0) return;
        _anchorRow = 0; _anchorCol = 0; _focusRow = src.RowCount - 1; _focusCol = src.Columns.Count - 1;
        _wholeRowSelect = false;
        _pickedCols = null;
        Invalidate();
    }

    public void ClampSelection()
    {
        var src = Src;
        if (src == null) return;
        RecomputeGutter();
        if (src.RowCount == 0) { _anchorRow = _focusRow = -1; _pickedCols = null; return; }
        if (_pickedCols != null && (_pickedCols.Count == 0 || _pickedCols[^1] >= src.Columns.Count)) _pickedCols = null;
        if (_focusRow < 0 && src.Columns.Count > 0) { _anchorRow = _focusRow = 0; _anchorCol = _focusCol = 0; }
        _focusRow = Math.Min(_focusRow, src.RowCount - 1);
        _anchorRow = Math.Min(_anchorRow, src.RowCount - 1);
        if (_x.Length != src.Columns.Count + 1 || src.Columns.Any(c => !c.UserSized && c.SizedSample < 50 && src.RowCount > c.SizedSample)) AutoSize(false);
    }

    private void EnsureVisible(int r, int c)
    {
        double top = r * RowHeight;
        double vp = ActualHeight - HeaderHeight;
        double v = _v;
        if (top < v) v = top;
        else if (top + RowHeight > v + vp) v = top + RowHeight - vp + 2;
        double h = _h;
        int frozen = _host.FrozenColumns;
        if (c >= frozen && _x.Length > c + 1)
        {
            double frozenW = frozen > 0 ? _x[Math.Min(frozen, _x.Length - 1)] : 0;
            double l = _x[c] - frozenW, rr = _x[c + 1] - frozenW, hvp = ActualWidth - GutterWidth - frozenW;
            if (l < h) h = l;
            else if (rr > h + hvp) h = rr - hvp + 2;
        }
        if (v != _v || h != _h) _host.ScrollTo(h, v);
    }

    private void AutoSizeColumn(int c)
    {
        var src = Src;
        if (src == null || c < 0 || c >= src.Columns.Count) return;
        int maxLen = src.Columns[c].Name.Length + 3;
        int first = (int)(_v / RowHeight);
        int end = Math.Min(src.RowCount, first + 500);
        for (int r = Math.Max(0, first - 100); r < end; r++)
        {
            var v = src.GetCell(r, c);
            if (v != null && v.Length > maxLen) maxLen = Math.Min(v.Length, 200);
        }
        src.Columns[c].Width = Math.Clamp(maxLen * _charW + 22, 40, 900);
        RebuildX();
        _host.UpdateScroll();
        PositionEditor();
        Invalidate();
    }

    // ------------------------------------------------------------------ context menu

    private void OpenContextMenuAtFocus()
    {
        if (_focusRow < 0 || _focusCol < 0 || _focusCol + 1 >= _x.Length) { OpenContextMenu(new Point(GutterWidth + 4, HeaderHeight + 4)); return; }
        int frozen = _host.FrozenColumns;
        double x = (_focusCol < frozen ? GutterWidth + _x[_focusCol] : GutterWidth - _h + _x[_focusCol]) + 4;
        double y = HeaderHeight + _focusRow * RowHeight - _v + RowHeight / 2;
        OpenContextMenu(new Point(Math.Clamp(x, 0, Math.Max(0, ActualWidth - 1)), Math.Clamp(y, 0, Math.Max(0, ActualHeight - 1))), keyboard: true);
    }

    private void OpenContextMenu(Point pt, bool keyboard = false)
    {
        var src = Src;
        if (src == null) return;
        int r = RowAt(pt.Y), c = ColumnAt(pt.X, out _);
        var menu = new ContextMenu();
        static MenuItem Item(string header, Action a, string? gesture = null)
        {
            var mi = new MenuItem { Header = header.Replace("_", "__") };
            if (gesture != null) mi.InputGestureText = gesture;
            mi.Click += (_, _) => a();
            return mi;
        }
        menu.Items.Add(Item("Copy", () => _ = _host.CopyAsync(TextFormat.Tsv, false, _wholeRowSelect), "Ctrl+C"));
        menu.Items.Add(Item("Copy with headers", () => _ = _host.CopyAsync(TextFormat.Tsv, true, _wholeRowSelect), "Ctrl+Shift+C"));
        var copyAs = new MenuItem { Header = "Copy as" };
        copyAs.Items.Add(Item("CSV", () => _ = _host.CopyAsync(TextFormat.Csv, true, _wholeRowSelect)));
        // JSON and INSERT copy whole rows unless the user picked columns with Ctrl+click
        copyAs.Items.Add(Item("JSON", () => _ = _host.CopyAsync(TextFormat.Json, true, _pickedCols == null)));
        copyAs.Items.Add(Item("SQL INSERT", () => _ = _host.CopyAsync(TextFormat.SqlInsert, true, _pickedCols == null)));
        copyAs.Items.Add(Item("Markdown", () => _ = _host.CopyAsync(TextFormat.Markdown, true, _wholeRowSelect)));
        copyAs.Items.Add(Item("HTML", () => _ = _host.CopyAsync(TextFormat.Html, true, _wholeRowSelect)));
        copyAs.Items.Add(Item("Column names", () =>
        {
            var names = string.Join(", ", SelectedColumns.Select(i => DbMaster.Core.Sql.Ident.Quote(src.Columns[i].Name)));
            _ = Dialogs.CopyTextAsync(names);
        }));
        menu.Items.Add(copyAs);
        menu.Items.Add(new Separator());
        if (c >= 0 && r >= 0 && ValueHelperPanel.KindFor(src.Columns[c]) != ValueHelperPanel.HelperKind.None)
            menu.Items.Add(Item(ValueHelperPanel.KindFor(src.Columns[c]) is ValueHelperPanel.HelperKind.UnixInteger ? "Unix time helper…" : "Value helper…", ShowValueHelper, "F4"));
        menu.Items.Add(Item("Select all", SelectAllCells, "Ctrl+A"));
        menu.Items.Add(Item("Auto-size columns", () => { AutoSize(true); _host.UpdateScroll(); PositionEditor(); Invalidate(); }));
        if (c >= 0)
            menu.Items.Add(Item(_host.FrozenColumns == c + 1 ? "Unfreeze columns" : $"Freeze up to \"{src.Columns[c].Name}\"",
                () => _host.FrozenColumns = _host.FrozenColumns == c + 1 ? 0 : c + 1));
        _host.BuildContextMenu(new GridContextEventArgs(r, c, menu));
        menu.PlacementTarget = this;
        if (keyboard)
        {
            menu.Placement = PlacementMode.Relative;
            menu.HorizontalOffset = pt.X;
            menu.VerticalOffset = pt.Y;
        }
        else menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    // ------------------------------------------------------------------ child elements (editor)

    private void AddChild(UIElement e)
    {
        _kids.Add(e);
        AddVisualChild(e);
        AddLogicalChild(e);
        InvalidateMeasure();
    }

    private void RemoveChild(UIElement? e)
    {
        if (e == null || !_kids.Remove(e)) return;
        RemoveVisualChild(e);
        RemoveLogicalChild(e);
        InvalidateMeasure();
    }

    protected override int VisualChildrenCount => _kids.Count;

    protected override Visual GetVisualChild(int index) => _kids[index];

    protected override IEnumerator LogicalChildren => _kids.ToList().GetEnumerator();

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var k in _kids) k.Measure(_editorRect.Size);
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var k in _kids) k.Arrange(_editorRect);
        return finalSize;
    }

    // ------------------------------------------------------------------ editing

    public void BeginEdit(string? initialText)
    {
        if (_editor != null) CommitEdit();
        var src = Src;
        if (src == null || src.IsReadOnly || _focusRow < 0 || _focusCol < 0 || _focusRow >= src.RowCount || _focusCol >= src.Columns.Count) return;
        if (_x.Length != src.Columns.Count + 1) return;
        if (src.Columns[_focusCol].IsReadOnly) return;
        if (src.GetRowState(_focusRow) == CellState.Deleted) return;
        _editRow = _focusRow;
        _editCol = _focusCol;
        EnsureVisible(_editRow, _editCol);
        var value = src.GetCell(_editRow, _editCol);
        var multiline = value != null && value.Contains('\n');
        var kind = ValueHelperPanel.KindFor(src.Columns[_editCol]);
        bool hasHelper = kind != ValueHelperPanel.HelperKind.None;
        var ed = new TextBox
        {
            Text = initialText ?? value ?? "",
            FontSize = _host.CellFontSize,
            Padding = new Thickness(5, 0, hasHelper ? 24 : 5, 0),
            MinHeight = 0,
            MinWidth = 0,
            BorderThickness = new Thickness(1.5),
            AcceptsReturn = multiline,
            TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
            VerticalContentAlignment = multiline ? VerticalAlignment.Top : VerticalAlignment.Center,
            VerticalScrollBarVisibility = multiline ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
        };
        ed.SetResourceReference(Control.FontFamilyProperty, "UiFont");
        ed.SetResourceReference(Control.BorderBrushProperty, "SelectionBorder");
        var host = new Grid();
        host.Children.Add(ed);
        if (hasHelper)
        {
            var helper = new Button
            {
                Content = new AppIcon
                {
                    Kind = kind is ValueHelperPanel.HelperKind.Temporal or ValueHelperPanel.HelperKind.UnixInteger ? IconKind.CalendarRange : IconKind.AutoFix,
                    Width = 14, Height = 14,
                },
                Focusable = false,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Stretch,
            }.Styled("ToolButton");
            helper.Padding = new Thickness(4, 0, 4, 0);
            helper.Margin = new Thickness(0, 2, 3, 2);
            helper.MinHeight = 0;
            helper.MinWidth = 0;
            helper.Tip("Value helper (F4)");
            helper.Click += (_, _) => ShowValueHelper();
            host.Children.Add(helper);
        }
        ed.PreviewKeyDown += EditorKeyDown;
        ed.LostKeyboardFocus += (_, e) =>
        {
            if (_editor != ed) return;
            // the editor's own context menu (cut/copy/paste) keeps the edit open
            if (e.NewFocus is DependencyObject d && (d is MenuItem or System.Windows.Controls.ContextMenu || (d is Visual v && host.IsAncestorOf(v)))) return;
            // focus went to another control: keep it there
            CommitEdit(refocus: e.NewFocus == null || (e.NewFocus is Visual nv && IsAncestorOf(nv)));
        };
        _editor = ed;
        _editorHost = host;
        AddChild(host);
        PositionEditor();
        if (initialText != null) ed.CaretIndex = ed.Text.Length;
        else ed.SelectAll();
        if (!ed.Focus())
            UiThread.Post(() => { if (_editor == ed) ed.Focus(); }, DispatcherPriority.Input);
        Invalidate();
    }

    private void EditorKeyDown(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        bool shift = (mods & ModifierKeys.Shift) != 0;
        if (e.Key == Key.F4 || (e.Key == Key.System && e.SystemKey == Key.Down))
        {
            ShowValueHelper();
            e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                CancelEdit();
                e.Handled = true;
                break;
            case Key.Enter when !(_editor?.AcceptsReturn ?? false) || CtrlDown(mods):
                CommitEdit();
                Select(_focusRow + (shift ? -1 : 1), _focusCol, false, true);
                e.Handled = true;
                break;
            case Key.Tab:
                CommitEdit();
                Select(_focusRow, _focusCol + (shift ? -1 : 1), false, true);
                e.Handled = true;
                break;
        }
    }

    private void PositionEditor()
    {
        if (_editor == null || _editorHost == null || _editCol + 1 >= _x.Length) return;
        int frozen = _host.FrozenColumns;
        double x = _editCol < frozen ? GutterWidth + _x[_editCol] : GutterWidth - _h + _x[_editCol];
        double y = HeaderHeight + _editRow * RowHeight - _v;
        double w = Math.Max(60, _x[_editCol + 1] - _x[_editCol] + 1);
        double h = _editor.AcceptsReturn ? RowHeight * 4 : RowHeight + 1;
        _editorHost.Width = w;
        _editorHost.Height = h;
        _editorRect = new Rect(Px(x), Px(y), w, h);
        InvalidateArrange();
    }

    // ------------------------------------------------------------------ value helper

    private Popup? _popup;

    /// <summary>The helper panel currently shown (for tests).</summary>
    public ValueHelperPanel? OpenHelper { get; private set; }

    /// <summary>Calendar / Unix time / true-false / UUID / JSON helper for the focused cell (F4, Alt+Down).</summary>
    public void ShowValueHelper()
    {
        var src = Src;
        if (OpenHelper != null) return; // a second F4 would stack another popup on the same cell
        if (src == null || _focusRow < 0 || _focusCol < 0 || _focusRow >= src.RowCount || _focusCol >= src.Columns.Count || _focusCol + 1 >= _x.Length) return;
        var col = src.Columns[_focusCol];
        if (ValueHelperPanel.KindFor(col) == ValueHelperPanel.HelperKind.None) return;
        int row = _focusRow, c = _focusCol;
        string? current = src.GetCell(row, c);
        if (_editor != null) { current = _editor.Text; CancelEdit(); }
        if (current == Core.Editing.ChangeSet.Default) current = null;
        bool canApply = !src.IsReadOnly && !col.IsReadOnly && src.GetRowState(row) != CellState.Deleted;

        // the popup opens under the cell
        EnsureVisible(row, c);
        int frozen = _host.FrozenColumns;
        double x = c < frozen ? GutterWidth + _x[c] : GutterWidth - _h + _x[c];
        double y = HeaderHeight + row * RowHeight - _v;

        var panel = new ValueHelperPanel(col, current, canApply, framed: false);
        var frame = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Child = panel,
        };
        frame.SetResourceReference(Border.BackgroundProperty, "Bg2");
        frame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        // a popup is not in the window's tree, so it does not inherit the window's text settings
        frame.SetResourceReference(TextElement.ForegroundProperty, "TextBrush");
        TextElement.SetFontFamily(frame, TextElement.GetFontFamily(this));
        TextElement.SetFontSize(frame, 13);
        TextOptions.SetTextFormattingMode(frame, TextFormattingMode.Display);

        var popup = new Popup
        {
            Child = frame,
            PlacementTarget = this,
            Placement = PlacementMode.Bottom,
            PlacementRectangle = new Rect(x, y, Math.Max(0, _x[c + 1] - _x[c]), RowHeight),
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.None,
        };
        frame.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
        };
        panel.Applied += v =>
        {
            if (canApply && src.SetCell(row, c, v)) _host.RaiseEditCommitted(row, c);
            popup.IsOpen = false;
            Invalidate();
        };
        popup.Closed += (_, _) =>
        {
            if (OpenHelper == panel) OpenHelper = null;
            if (_popup == popup) _popup = null;
            Focus();
        };
        OpenHelper = panel;
        _popup = popup;
        UiThread.Post(() =>
        {
            if (OpenHelper != panel) return;
            popup.IsOpen = true;
            UiThread.Post(() => frame.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)), DispatcherPriority.Input);
        }, DispatcherPriority.Loaded);
    }

    public void CommitEdit() => CommitEdit(refocus: true);

    private void CommitEdit(bool refocus)
    {
        if (_editor == null) return;
        var ed = _editor;
        var host = _editorHost;
        _editor = null;
        _editorHost = null;
        var src = Src;
        var text = ed.Text;
        bool valid = src != null && _editRow >= 0 && _editRow < src.RowCount && _editCol >= 0 && _editCol < src.Columns.Count;
        var original = valid ? src!.GetCell(_editRow, _editCol) : null;
        RemoveChild(host);
        if (valid && text != (original ?? "") && src!.SetCell(_editRow, _editCol, text))
            _host.RaiseEditCommitted(_editRow, _editCol);
        if (refocus) Focus();
        Invalidate();
    }

    public void CancelEdit()
    {
        if (_editor == null) return;
        var host = _editorHost;
        _editor = null;
        _editorHost = null;
        RemoveChild(host);
        Focus();
        Invalidate();
    }
}
