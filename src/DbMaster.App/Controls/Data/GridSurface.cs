using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using DbMaster.Core.Transfer;
using DbMaster.App.Controls;

namespace DbMaster.App.Controls.Data;

public sealed class GridSurface : Control
{
    private readonly DataGridView _host;
    private double _h, _v;
    private int _anchorRow = -1, _anchorCol = -1, _focusRow = -1, _focusCol = -1;
    private bool _wholeRowSelect;
    private List<int>? _pickedCols; // non-adjacent columns picked with Ctrl+click, sorted
    private double[] _x = Array.Empty<double>(); // left edge (unscrolled) of each column
    private double _charW = 7;
    private bool _metricsValid;
    private Typeface _cellFace, _cellItalic, _headFace;
    private readonly Dictionary<(string, int, int), TextLayout> _textCache = new();
    private Palette _p = null!;

    // drag state
    private int _resizeCol = -1;
    private double _resizeStartX, _resizeStartW;
    private bool _dragSelecting;

    // editing
    private TextBox? _editor;
    private int _editRow = -1, _editCol = -1;

    public GridSurface(DataGridView host)
    {
        _host = host;
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursor.Default;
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
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ metrics

    public void InvalidateMetrics()
    {
        _metricsValid = false;
        _textCache.Clear();
        InvalidateVisual();
    }

    private void EnsureMetrics()
    {
        if (_metricsValid) return;
        var family = this.TryFindResource("UiFont", out var f) && f is FontFamily ff ? ff : FontFamily.Default;
        _cellFace = new Typeface(family);
        _cellItalic = new Typeface(family, FontStyle.Italic);
        _headFace = new Typeface(family, FontStyle.Normal, FontWeight.SemiBold);
        var probe = new TextLayout("0000000000", _cellFace, _host.CellFontSize, Brushes.Black);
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
        GutterWidth = _host.ShowRowNumbers ? Math.Max(36, digits * _charW * 0.9 + 18) : 0;
    }

    public void ResetForSource()
    {
        CancelEdit();
        _textCache.Clear();
        EnsureMetrics();
        AutoSize(force: false);
        _h = _v = 0;
        _host.ScrollTo(0, 0);
        if (Src != null && Src.RowCount > 0 && Src.Columns.Count > 0) { _anchorRow = _focusRow = 0; _anchorCol = _focusCol = 0; }
        else { _anchorRow = _focusRow = _anchorCol = _focusCol = -1; }
        _wholeRowSelect = false;
        _pickedCols = null;
        InvalidateVisual();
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
        for (int c = 0; c < src.Columns.Count; c++) _x[c + 1] = _x[c] + Math.Max(24, src.Columns[c].Width);
    }

    public void SetOffset(double h, double v)
    {
        _h = h;
        _v = v;
        PositionEditor();
        InvalidateVisual();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _host.UpdateScroll();
    }

    // ------------------------------------------------------------------ palette

    private sealed class Palette
    {
        public IImmutableSolidColorBrush Bg = null!, Header = null!, Stripe = null!, Line = null!, Text = null!, Dim = null!, Faint = null!,
            Null = null!, Number = null!, Sel = null!, SelBorder = null!, Accent = null!, Modified = null!, Inserted = null!, Deleted = null!, Danger = null!;
        public ImmutablePen LinePen = null!, FocusPen = null!, HeaderLinePen = null!;
        public ThemeVariant Variant = ThemeVariant.Default;
    }

    private IImmutableSolidColorBrush B(string key, string fallback)
    {
        if (this.TryFindResource(key, ActualThemeVariant, out var v) && v is Color c) return new ImmutableSolidColorBrush(c);
        return new ImmutableSolidColorBrush(Color.Parse(fallback));
    }

    private Palette GetPalette()
    {
        if (_p != null && _p.Variant == ActualThemeVariant) return _p;
        var p = new Palette
        {
            Variant = ActualThemeVariant,
            Bg = B("Bg1Color", "#1B1E25"), Header = B("HeaderBgColor", "#1E2129"), Stripe = B("StripeColor", "#191C22"),
            Line = B("GridLineColor", "#252A33"), Text = B("TextColor", "#E5E8EE"), Dim = B("TextDimColor", "#9AA3B2"),
            Faint = B("TextFaintColor", "#6B7383"), Null = B("NullColor", "#5E6676"), Number = B("NumberColor", "#8FC1FF"),
            Sel = B("SelectionColor", "#24406D"), SelBorder = B("SelectionBorderColor", "#4F8CFF"), Accent = B("AccentColor", "#4F8CFF"),
            Modified = B("ModifiedColor", "#3A3418"), Inserted = B("InsertedColor", "#173826"), Deleted = B("DeletedColor", "#3D1D21"),
            Danger = B("DangerColor", "#F26B6B"),
        };
        p.LinePen = new ImmutablePen(p.Line, 1);
        p.HeaderLinePen = new ImmutablePen(B("BorderColor", "#2C313C"), 1);
        p.FocusPen = new ImmutablePen(p.SelBorder, 1.5);
        _textCache.Clear();
        _p = p;
        return p;
    }

    // ------------------------------------------------------------------ rendering

    private TextLayout Text(string s, int style, double maxWidth)
    {
        // style: 0 normal, 1 dim, 2 null(italic), 3 number, 4 header, 5 header-type, 6 deleted
        int w = (int)maxWidth;
        var key = (s, style, w);
        if (_textCache.TryGetValue(key, out var tl)) return tl;
        if (_textCache.Count > 8000) _textCache.Clear();
        var p = _p;
        IBrush brush = style switch { 1 => p.Dim, 2 => p.Null, 3 => p.Number, 5 => p.Faint, 6 => p.Faint, _ => p.Text };
        var face = style switch { 2 => _cellItalic, 4 => _headFace, _ => _cellFace };
        double size = style == 5 ? _host.CellFontSize - 2 : _host.CellFontSize;
        // Pre-truncate long values: there is no point shaping 10k characters for a 200px cell.
        int maxChars = (int)(maxWidth / Math.Max(3, _charW * 0.55)) + 4;
        var display = s.Length > maxChars ? s[..maxChars] : s;
        // TextLayout formats its lines once; FormattedText would re-format on every draw.
        tl = new TextLayout(display, face, size, brush, TextAlignment.Left, TextWrapping.NoWrap, TextTrimming.CharacterEllipsis,
            style == 6 ? TextDecorations.Strikethrough : null, FlowDirection.LeftToRight, Math.Max(1, maxWidth), double.PositiveInfinity, double.NaN, 0, 1);
        _textCache[key] = tl;
        return tl;
    }

    private static string Flatten(string v)
    {
        if (v.IndexOfAny(new[] { '\n', '\r', '\t' }) < 0) return v;
        var s = v.Length > 400 ? v[..400] : v;
        return s.Replace("\r\n", " ⏎ ").Replace('\n', '⏎').Replace('\r', ' ').Replace('\t', ' ');
    }

    public double LastRenderMs { get; private set; }

    public override void Render(DrawingContext ctx)
    {
        var __sw = System.Diagnostics.Stopwatch.StartNew();
        try { RenderCore(ctx); } finally { LastRenderMs = __sw.Elapsed.TotalMilliseconds; }
    }

    private void RenderCore(DrawingContext ctx)
    {
        EnsureMetrics();
        var p = GetPalette();
        var b = Bounds;
        ctx.FillRectangle(p.Bg, new Rect(b.Size));
        var src = Src;
        if (src == null || src.Columns.Count == 0)
        {
            return;
        }
        if (_x.Length != src.Columns.Count + 1) { AutoSize(false); RecomputeGutter(); }

        int rowCount = src.RowCount;
        double rh = RowHeight, hh = HeaderHeight, gw = GutterWidth;
        int first = Math.Max(0, (int)(_v / rh));
        int visible = (int)Math.Ceiling((b.Height - hh) / rh) + 1;
        int last = Math.Min(rowCount - 1, first + visible);
        double yOff = hh - (_v - first * rh);
        int frozen = Math.Min(_host.FrozenColumns, src.Columns.Count);
        double frozenW = frozen > 0 ? _x[frozen] : 0;
        var sel = SelectionRect;

        // Which scrolled columns are visible
        double viewLeft = _h + frozenW, viewRight = _h + (b.Width - gw);
        int cFirst = frozen, cLast = src.Columns.Count - 1;
        while (cFirst < src.Columns.Count && _x[cFirst + 1] <= viewLeft) cFirst++;
        while (cLast > cFirst && _x[cLast] >= viewRight) cLast--;

        // Body
        using (ctx.PushClip(new Rect(gw, hh, Math.Max(0, b.Width - gw), Math.Max(0, b.Height - hh))))
        {
            for (int r = first; r <= last; r++)
            {
                double y = yOff + (r - first) * rh;
                var rowState = src.GetRowState(r);
                IBrush? rowBg = rowState switch
                {
                    CellState.Inserted => p.Inserted, CellState.Deleted => p.Deleted,
                    _ => _host.AlternateRows && r % 2 == 1 ? p.Stripe : null,
                };
                if (rowBg != null) ctx.FillRectangle(rowBg, new Rect(gw, y, b.Width - gw, rh));
                DrawCells(ctx, src, r, y, cFirst, cLast, gw - _h, sel, rowState, p);
                if (frozen > 0)
                {
                    ctx.FillRectangle(rowBg ?? p.Bg, new Rect(gw, y, frozenW, rh));
                    DrawCells(ctx, src, r, y, 0, frozen - 1, gw, sel, rowState, p);
                }
                ctx.DrawLine(p.LinePen, new Point(gw, Math.Floor(y + rh) + 0.5), new Point(b.Width, Math.Floor(y + rh) + 0.5));
            }
            // Vertical lines
            double bodyBottom = Math.Min(b.Height, yOff + (last - first + 1) * rh);
            for (int c = cFirst; c <= cLast; c++)
            {
                double x = Math.Floor(gw - _h + _x[c + 1]) + 0.5;
                if (x > gw + frozenW) ctx.DrawLine(p.LinePen, new Point(x, hh), new Point(x, bodyBottom));
            }
            for (int c = 0; c < frozen; c++)
            {
                double x = Math.Floor(gw + _x[c + 1]) + 0.5;
                ctx.DrawLine(c == frozen - 1 ? p.HeaderLinePen : p.LinePen, new Point(x, hh), new Point(x, bodyBottom));
            }
            // Focus cell
            if (_focusRow >= first && _focusRow <= last && _focusCol >= 0 && _focusCol < src.Columns.Count && _editor == null)
            {
                double fx = _focusCol < frozen ? gw + _x[_focusCol] : gw - _h + _x[_focusCol];
                double fy = yOff + (_focusRow - first) * rh;
                ctx.DrawRectangle(null, p.FocusPen, new Rect(fx + 0.75, fy + 0.75, _x[_focusCol + 1] - _x[_focusCol] - 1.5, rh - 1.5));
            }
        }

        // Header
        ctx.FillRectangle(p.Header, new Rect(0, 0, b.Width, hh));
        using (ctx.PushClip(new Rect(gw + frozenW, 0, Math.Max(0, b.Width - gw - frozenW), hh)))
            for (int c = cFirst; c <= cLast; c++) DrawHeader(ctx, src.Columns[c], c, gw - _h + _x[c], p, sel);
        using (ctx.PushClip(new Rect(gw, 0, frozenW, hh)))
            for (int c = 0; c < frozen; c++) DrawHeader(ctx, src.Columns[c], c, gw + _x[c], p, sel);
        ctx.DrawLine(p.HeaderLinePen, new Point(0, hh - 0.5), new Point(b.Width, hh - 0.5));

        // Gutter (row numbers)
        if (gw > 0)
        {
            ctx.FillRectangle(p.Header, new Rect(0, hh, gw, b.Height - hh));
            using (ctx.PushClip(new Rect(0, hh, gw, Math.Max(0, b.Height - hh))))
            {
                for (int r = first; r <= last; r++)
                {
                    double y = yOff + (r - first) * rh;
                    bool inSel = sel.r0 >= 0 && r >= sel.r0 && r <= sel.r1;
                    if (inSel) ctx.FillRectangle(p.Sel, new Rect(0, y, gw, rh));
                    var rs = src.GetRowState(r);
                    var label = rs == CellState.Inserted ? "+" : (r + 1).ToString(CultureInfo.InvariantCulture);
                    var ft = Text(label, rs == CellState.Inserted ? 3 : 1, gw - 8);
                    ft.Draw(ctx, new Point(gw - 6 - ft.Width, y + (rh - ft.Height) / 2));
                }
            }
            ctx.DrawLine(p.HeaderLinePen, new Point(gw - 0.5, 0), new Point(gw - 0.5, b.Height));
        }
    }

    private void DrawCells(DrawingContext ctx, IGridSource src, int r, double y, int c0, int c1, double xBase, (int r0, int c0, int r1, int c1) sel, CellState rowState, Palette p)
    {
        double rh = RowHeight;
        for (int c = c0; c <= c1; c++)
        {
            double x = xBase + _x[c];
            double w = _x[c + 1] - _x[c];
            var col = src.Columns[c];
            bool selected = sel.r0 >= 0 && r >= sel.r0 && r <= sel.r1 && c >= sel.c0 && c <= sel.c1 && ColSelected(c);
            var st = rowState == CellState.Normal ? src.GetCellState(r, c) : rowState;
            if (selected) ctx.FillRectangle(p.Sel, new Rect(x, y, w, rh));
            else if (st == CellState.Modified) ctx.FillRectangle(p.Modified, new Rect(x, y, w, rh));
            else if (st == CellState.Error) ctx.FillRectangle(p.Deleted, new Rect(x, y, w, rh));

            var v = src.GetCell(r, c);
            TextLayout ft;
            bool right = false;
            double maxW = w - 12;
            if (maxW < 4) continue;
            if (v == null) ft = Text(_host.NullText, 2, maxW);
            else if (col.IsBoolean) ft = Text(v is "t" or "true" ? "true" : v is "f" or "false" ? "false" : v, 3, maxW);
            else if (col.IsNumeric) { ft = Text(v, rowState == CellState.Deleted ? 6 : 3, maxW); right = true; }
            else ft = Text(Flatten(v), rowState == CellState.Deleted ? 6 : 0, maxW);
            double tx = right ? x + w - 6 - ft.Width : x + 6;
            ft.Draw(ctx, new Point(tx, y + (rh - ft.Height) / 2));
        }
    }

    private void DrawHeader(DrawingContext ctx, GridColumn col, int c, double x, Palette p, (int r0, int c0, int r1, int c1) sel)
    {
        double w = _x[c + 1] - _x[c];
        double hh = HeaderHeight;
        if (sel.r0 >= 0 && c >= sel.c0 && c <= sel.c1 && ColSelected(c)) ctx.FillRectangle(p.Sel, new Rect(x, 0, w, hh));
        double left = x + 8;
        if (col.IsKey || col.IsForeignKey)
        {
            var kb = col.IsKey ? new ImmutableSolidColorBrush(Color.Parse("#E5B53A")) : p.Accent;
            ctx.DrawEllipse(kb, null, new Point(left + 3, _host.ShowTypesInHeader ? hh * 0.36 : hh / 2), 3, 3);
            left += 10;
        }
        double sortW = col.Sort != 0 ? 14 : 0;
        var name = Text(col.Name, 4, Math.Max(4, w - (left - x) - 8 - sortW));
        if (_host.ShowTypesInHeader)
        {
            name.Draw(ctx, new Point(left, hh * 0.36 - name.Height / 2));
            var type = Text(col.TypeName, 5, Math.Max(4, w - (left - x) - 8));
            type.Draw(ctx, new Point(left, hh * 0.72 - type.Height / 2));
        }
        else name.Draw(ctx, new Point(left, (hh - name.Height) / 2));
        if (col.Sort != 0)
        {
            double sx = x + w - 14, sy = _host.ShowTypesInHeader ? hh * 0.36 : hh / 2;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                if (col.Sort > 0) { g.BeginFigure(new Point(sx, sy + 2.5), true); g.LineTo(new Point(sx + 7, sy + 2.5)); g.LineTo(new Point(sx + 3.5, sy - 2.5)); }
                else { g.BeginFigure(new Point(sx, sy - 2.5), true); g.LineTo(new Point(sx + 7, sy - 2.5)); g.LineTo(new Point(sx + 3.5, sy + 2.5)); }
                g.EndFigure(true);
            }
            ctx.DrawGeometry(p.Accent, null, geo);
        }
        ctx.DrawLine(p.HeaderLinePen, new Point(Math.Floor(x + w) + 0.5, 4), new Point(Math.Floor(x + w) + 0.5, hh - 4));
    }

    // ------------------------------------------------------------------ hit testing

    private int ColumnAt(double px, out double colLeftOnScreen)
    {
        colLeftOnScreen = 0;
        var src = Src;
        if (src == null || px < GutterWidth) return -1;
        int frozen = Math.Min(_host.FrozenColumns, src.Columns.Count);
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

    // ------------------------------------------------------------------ input

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var pt = e.GetPosition(this);
        if (_resizeCol >= 0 && Src != null)
        {
            Src.Columns[_resizeCol].Width = Math.Max(30, _resizeStartW + (pt.X - _resizeStartX));
            Src.Columns[_resizeCol].UserSized = true;
            RebuildX();
            _host.UpdateScroll();
            PositionEditor();
            InvalidateVisual();
            return;
        }
        if (_dragSelecting && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            int r = RowAt(Math.Clamp(pt.Y, HeaderHeight + 1, Bounds.Height - 1));
            int c = _wholeRowSelect ? _focusCol : ColumnAt(Math.Clamp(pt.X, GutterWidth + 1, Bounds.Width - 1), out _);
            if (r >= 0 && c >= 0 && (r != _focusRow || c != _focusCol))
            {
                _focusRow = r; _focusCol = c;
                EnsureVisible(r, c);
                InvalidateVisual();
            }
            return;
        }
        Cursor = ResizeHandleAt(pt) >= 0 ? new Cursor(StandardCursorType.SizeWestEast) : Cursor.Default;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var src = Src;
        if (src == null) return;
        var pt = e.GetPosition(this);
        var props = e.GetCurrentPoint(this).Properties;
        if (_editor != null && !_editor.Bounds.Contains(pt)) CommitEdit();
        Focus();

        int rh = ResizeHandleAt(pt);
        if (rh >= 0 && props.IsLeftButtonPressed)
        {
            if (e.ClickCount == 2) { AutoSizeColumn(rh); return; }
            _resizeCol = rh;
            _resizeStartX = pt.X;
            _resizeStartW = src.Columns[rh].Width;
            e.Pointer.Capture(this);
            return;
        }

        if (pt.Y < HeaderHeight)
        {
            int c = ColumnAt(pt.X, out _);
            if (c >= 0 && props.IsLeftButtonPressed)
            {
                if (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta))
                    ToggleColumn(c, allRows: true); // whole columns, adjacent or not
                else _host.RaiseHeaderClicked(c, e.KeyModifiers);
            }
            else if (pt.X < GutterWidth && props.IsLeftButtonPressed) SelectAllCells();
            return;
        }

        int r = RowAt(pt.Y);
        if (r < 0) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrlKey = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (pt.X < GutterWidth)
        {
            _pickedCols = null;
            if (!(props.IsRightButtonPressed && SelectionRect.r0 <= r && r <= SelectionRect.r1 && _wholeRowSelect))
            {
                _wholeRowSelect = true;
                if (!shift) { _anchorRow = r; _anchorCol = 0; }
                _focusRow = r;
                _focusCol = Math.Max(0, _focusCol);
            }
            _dragSelecting = props.IsLeftButtonPressed;
        }
        else
        {
            int c = ColumnAt(pt.X, out _);
            if (c < 0) return;
            var s = SelectionRect;
            bool insideSel = s.r0 >= 0 && r >= s.r0 && r <= s.r1 && c >= s.c0 && c <= s.c1 && ColSelected(c);
            if (props.IsRightButtonPressed && insideSel) { /* keep selection for context menu */ }
            else if (ctrlKey && props.IsLeftButtonPressed) { ToggleColumn(c, allRows: false); return; }
            else
            {
                _wholeRowSelect = false;
                _pickedCols = null;
                if (!shift) { _anchorRow = r; _anchorCol = c; }
                _focusRow = r; _focusCol = c;
                if (e.ClickCount == 2 && props.IsLeftButtonPressed)
                {
                    _host.RaiseDoubleClick(r, c);
                    return;
                }
                _dragSelecting = props.IsLeftButtonPressed;
            }
        }
        if (_dragSelecting) e.Pointer.Capture(this);
        _host.RaiseCurrent(_focusRow, _focusCol);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_resizeCol >= 0 || _dragSelecting)
        {
            _resizeCol = -1;
            _dragSelecting = false;
            e.Pointer.Capture(null);
            _host.RaiseCurrent(_focusRow, _focusCol);
        }
        if (e.InitialPressMouseButton == MouseButton.Right) OpenContextMenu(e.GetPosition(this));
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        double dy = e.Delta.Y, dx = e.Delta.X;
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && dx == 0) { dx = dy; dy = 0; }
        _host.ScrollTo(_h - dx * 60, _v - dy * RowHeight * 3);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var src = Src;
        if (src == null || src.Columns.Count == 0 || e.Handled) return;
        if (_editor != null) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        int rows = src.RowCount, cols = src.Columns.Count;
        int page = Math.Max(1, (int)((Bounds.Height - HeaderHeight) / RowHeight) - 1);
        int r = Math.Max(0, _focusRow), c = Math.Max(0, _focusCol);

        if (e.Key == Key.Down && e.KeyModifiers.HasFlag(KeyModifiers.Alt)) { ShowValueHelper(); e.Handled = true; return; }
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
            case Key.Tab: c = shift ? c - 1 : c + 1; shift = false; break;
            case Key.A when ctrl: SelectAllCells(); e.Handled = true; return;
            case Key.F4:
                ShowValueHelper();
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
        if (rows == 0) return;
        r = Math.Clamp(r, 0, rows - 1);
        c = Math.Clamp(c, 0, cols - 1);
        _pickedCols = null;
        if (shift) { _focusRow = r; _focusCol = c; }
        else { _anchorRow = _focusRow = r; _anchorCol = _focusCol = c; _wholeRowSelect = false; }
        EnsureVisible(r, c);
        _host.RaiseCurrent(r, c);
        InvalidateVisual();
        e.Handled = true;
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        var src = Src;
        if (src == null || src.IsReadOnly || _editor != null || string.IsNullOrEmpty(e.Text) || char.IsControl(e.Text[0])) return;
        BeginEdit(e.Text);
        e.Handled = true;
    }

    public void Select(int row, int col, bool extend, bool scroll)
    {
        var src = Src;
        if (src == null || src.RowCount == 0) return;
        row = Math.Clamp(row, 0, src.RowCount - 1);
        col = Math.Clamp(col, 0, src.Columns.Count - 1);
        if (!extend) { _anchorRow = row; _anchorCol = col; _wholeRowSelect = false; }
        _pickedCols = null;
        _focusRow = row; _focusCol = col;
        if (scroll) EnsureVisible(row, col);
        _host.RaiseCurrent(row, col);
        InvalidateVisual();
    }

    public void SelectAllCells()
    {
        var src = Src;
        if (src == null || src.RowCount == 0) return;
        _anchorRow = 0; _anchorCol = 0; _focusRow = src.RowCount - 1; _focusCol = src.Columns.Count - 1;
        _wholeRowSelect = false;
        _pickedCols = null;
        InvalidateVisual();
    }

    public void ClampSelection()
    {
        var src = Src;
        if (src == null) return;
        RecomputeGutter();
        if (src.RowCount == 0) { _anchorRow = _focusRow = -1; _pickedCols = null; return; }
        if (_pickedCols != null && _pickedCols[^1] >= src.Columns.Count) _pickedCols = null;
        if (_focusRow < 0 && src.Columns.Count > 0) { _anchorRow = _focusRow = 0; _anchorCol = _focusCol = 0; }
        _focusRow = Math.Min(_focusRow, src.RowCount - 1);
        _anchorRow = Math.Min(_anchorRow, src.RowCount - 1);
        if (_x.Length != src.Columns.Count + 1 || src.Columns.Any(c => !c.UserSized && c.SizedSample < 50 && src.RowCount > c.SizedSample)) AutoSize(false);
    }

    private void EnsureVisible(int r, int c)
    {
        double top = r * RowHeight;
        double vp = Bounds.Height - HeaderHeight;
        double v = _v;
        if (top < v) v = top;
        else if (top + RowHeight > v + vp) v = top + RowHeight - vp + 2;
        double h = _h;
        int frozen = _host.FrozenColumns;
        if (c >= frozen && _x.Length > c + 1)
        {
            double frozenW = frozen > 0 ? _x[Math.Min(frozen, _x.Length - 1)] : 0;
            double l = _x[c] - frozenW, rr = _x[c + 1] - frozenW, hvp = Bounds.Width - GutterWidth - frozenW;
            if (l < h) h = l;
            else if (rr > h + hvp) h = rr - hvp + 2;
        }
        if (v != _v || h != _h) _host.ScrollTo(h, v);
    }

    private void AutoSizeColumn(int c)
    {
        var src = Src;
        if (src == null) return;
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
        InvalidateVisual();
    }

    // ------------------------------------------------------------------ context menu

    private void OpenContextMenu(Point pt)
    {
        var src = Src;
        if (src == null) return;
        int r = RowAt(pt.Y), c = ColumnAt(pt.X, out _);
        var menu = new ContextMenu();
        MenuItem Item(string header, Action a, string? gesture = null)
        {
            var mi = new MenuItem { Header = header.Replace("_", "__") };
            if (gesture != null) mi.InputGesture = KeyGesture.Parse(gesture);
            mi.Click += (_, _) => a();
            return mi;
        }
        menu.Items.Add(Item("Copy", () => _ = _host.CopyAsync(TextFormat.Tsv, false, _wholeRowSelect), "Ctrl+C"));
        menu.Items.Add(Item("Copy with headers", () => _ = _host.CopyAsync(TextFormat.Tsv, true, _wholeRowSelect), "Ctrl+Shift+C"));
        var copyAs = new MenuItem { Header = "Copy as".Replace("_", "__") };
        copyAs.Items.Add(Item("CSV", () => _ = _host.CopyAsync(TextFormat.Csv, true, _wholeRowSelect)));
        // JSON and INSERT copy whole rows unless the user picked columns with Ctrl+click
        copyAs.Items.Add(Item("JSON", () => _ = _host.CopyAsync(TextFormat.Json, true, _pickedCols == null)));
        copyAs.Items.Add(Item("SQL INSERT", () => _ = _host.CopyAsync(TextFormat.SqlInsert, true, _pickedCols == null)));
        copyAs.Items.Add(Item("Markdown", () => _ = _host.CopyAsync(TextFormat.Markdown, true, _wholeRowSelect)));
        copyAs.Items.Add(Item("HTML", () => _ = _host.CopyAsync(TextFormat.Html, true, _wholeRowSelect)));
        copyAs.Items.Add(Item("Column names", async () =>
        {
            var names = string.Join(", ", SelectedColumns.Select(i => DbMaster.Core.Sql.Ident.Quote(src.Columns[i].Name)));
            var cb = TopLevel.GetTopLevel(this)?.Clipboard;
            if (cb != null) await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(cb, names);
        }));
        menu.Items.Add(copyAs);
        menu.Items.Add(new Separator());
        if (c >= 0 && r >= 0 && ValueHelperPanel.KindFor(src.Columns[c]) != ValueHelperPanel.HelperKind.None)
            menu.Items.Add(Item(ValueHelperPanel.KindFor(src.Columns[c]) is ValueHelperPanel.HelperKind.UnixInteger ? "Unix time helper…" : "Value helper…", ShowValueHelper, "F4"));
        menu.Items.Add(Item("Select all", SelectAllCells, "Ctrl+A"));
        menu.Items.Add(Item("Auto-size columns", () => { AutoSize(true); _host.UpdateScroll(); InvalidateVisual(); }));
        if (c >= 0)
            menu.Items.Add(Item(_host.FrozenColumns == c + 1 ? "Unfreeze columns" : $"Freeze up to \"{src.Columns[c].Name}\"",
                () => _host.FrozenColumns = _host.FrozenColumns == c + 1 ? 0 : c + 1));
        _host.BuildContextMenu(new GridContextEventArgs(r, c, menu));
        menu.Open(this);
    }

    // ------------------------------------------------------------------ editing

    public void BeginEdit(string? initialText)
    {
        var src = Src;
        if (src == null || src.IsReadOnly || _focusRow < 0 || _focusCol < 0) return;
        if (src.Columns[_focusCol].IsReadOnly) return;
        if (src.GetRowState(_focusRow) == CellState.Deleted) return;
        _editRow = _focusRow;
        _editCol = _focusCol;
        EnsureVisible(_editRow, _editCol);
        var value = src.GetCell(_editRow, _editCol);
        var multiline = value != null && value.Contains('\n');
        _editor = new TextBox
        {
            Text = initialText ?? value ?? "",
            FontSize = _host.CellFontSize,
            Padding = new Thickness(5, 0),
            MinHeight = 0,
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(0),
            AcceptsReturn = multiline,
            VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Center,
        };
        if (ValueHelperPanel.KindFor(src.Columns[_editCol]) != ValueHelperPanel.HelperKind.None)
        {
            var helper = new Button
            {
                Content = new AppIcon { Kind = ValueHelperPanel.KindFor(src.Columns[_editCol]) is ValueHelperPanel.HelperKind.Temporal or ValueHelperPanel.HelperKind.UnixInteger
                    ? Material.Icons.MaterialIconKind.CalendarRange : Material.Icons.MaterialIconKind.AutoFix, Width = 14, Height = 14 },
                Focusable = false, Padding = new Thickness(4, 0), Margin = new Thickness(0), MinHeight = 0, Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
            };
            ToolTip.SetTip(helper, "Value helper (F4)");
            helper.Click += (_, _) => ShowValueHelper();
            _editor.InnerRightContent = helper;
        }
        _editor.KeyDown += EditorKeyDown;
        _editor.LostFocus += (_, _) => { if (_editor != null) CommitEdit(); };
        VisualChildren.Add(_editor);
        LogicalChildren.Add(_editor);
        PositionEditor();
        _editor.Focus();
        if (initialText != null) _editor.CaretIndex = _editor.Text?.Length ?? 0;
        else _editor.SelectAll();
        InvalidateVisual();
    }

    private void EditorKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F4:
            case Key.Down when e.KeyModifiers.HasFlag(KeyModifiers.Alt):
                ShowValueHelper();
                e.Handled = true;
                break;
            case Key.Escape:
                CancelEdit();
                e.Handled = true;
                break;
            case Key.Enter when !(_editor?.AcceptsReturn ?? false) || e.KeyModifiers.HasFlag(KeyModifiers.Control):
                CommitEdit();
                Select(_focusRow + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1), _focusCol, false, true);
                e.Handled = true;
                break;
            case Key.Tab:
                CommitEdit();
                Select(_focusRow, _focusCol + (e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1), false, true);
                e.Handled = true;
                break;
        }
    }

    private void PositionEditor()
    {
        if (_editor == null) return;
        int frozen = _host.FrozenColumns;
        double x = _editCol < frozen ? GutterWidth + _x[_editCol] : GutterWidth - _h + _x[_editCol];
        double y = HeaderHeight + _editRow * RowHeight - _v;
        _editor.Width = Math.Max(60, _x[_editCol + 1] - _x[_editCol] + 1);
        _editor.Height = _editor.AcceptsReturn ? RowHeight * 4 : RowHeight + 1;
        _editor.Tag = new Rect(x, y, _editor.Width, _editor.Height);
        InvalidateMeasure();
        InvalidateArrange();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (_editor != null) _editor.Measure(new Size(_editor.Width, _editor.Height));
        return new Size(0, 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_editor?.Tag is Rect r) _editor.Arrange(r);
        if (_anchor?.Tag is Rect ar) _anchor.Arrange(ar);
        return finalSize;
    }

    // ------------------------------------------------------------------ value helper

    private Border? _anchor;

    /// <summary>The helper panel currently shown (for tests).</summary>
    public ValueHelperPanel? OpenHelper { get; private set; }

    /// <summary>Calendar / Unix time / true-false / UUID / JSON helper for the focused cell (F4, Alt+Down).</summary>
    public void ShowValueHelper()
    {
        var src = Src;
        if (OpenHelper != null) return; // a second F4 would stack another flyout on the same anchor
        if (src == null || _focusRow < 0 || _focusCol < 0 || _focusRow >= src.RowCount) return;
        var col = src.Columns[_focusCol];
        if (ValueHelperPanel.KindFor(col) == ValueHelperPanel.HelperKind.None) return;
        int row = _focusRow, c = _focusCol;
        string? current = src.GetCell(row, c);
        if (_editor != null) { current = _editor.Text; CancelEdit(); }
        if (current == Core.Editing.ChangeSet.Default) current = null;
        bool canApply = !src.IsReadOnly && !col.IsReadOnly && src.GetRowState(row) != CellState.Deleted;

        // a transparent anchor over the cell positions the flyout under it
        if (_anchor != null) { VisualChildren.Remove(_anchor); LogicalChildren.Remove(_anchor); }
        int frozen = _host.FrozenColumns;
        double x = c < frozen ? GutterWidth + _x[c] : GutterWidth - _h + _x[c];
        double y = HeaderHeight + row * RowHeight - _v;
        _anchor = new Border { Background = Brushes.Transparent, IsHitTestVisible = false, Tag = new Rect(x, y, _x[c + 1] - _x[c], RowHeight) };
        VisualChildren.Add(_anchor);
        LogicalChildren.Add(_anchor);
        InvalidateArrange();

        var panel = new ValueHelperPanel(col, current, canApply, framed: false);
        var fly = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft, ShowMode = FlyoutShowMode.Standard };
        panel.Applied += v =>
        {
            if (canApply && src.SetCell(row, c, v)) _host.RaiseEditCommitted(row, c);
            fly.Hide();
            InvalidateVisual();
        };
        fly.Closed += (_, _) =>
        {
            OpenHelper = null;
            if (_anchor != null) { VisualChildren.Remove(_anchor); LogicalChildren.Remove(_anchor); _anchor = null; }
            Focus();
        };
        OpenHelper = panel;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => fly.ShowAt(_anchor ?? (Control)this), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    public void CommitEdit()
    {
        if (_editor == null) return;
        var ed = _editor;
        _editor = null;
        var src = Src;
        var text = ed.Text;
        var original = src?.GetCell(_editRow, _editCol);
        VisualChildren.Remove(ed);
        LogicalChildren.Remove(ed);
        if (src != null && text != (original ?? "") && src.SetCell(_editRow, _editCol, text))
            _host.RaiseEditCommitted(_editRow, _editCol);
        Focus();
        InvalidateVisual();
    }

    public void CancelEdit()
    {
        if (_editor == null) return;
        var ed = _editor;
        _editor = null;
        VisualChildren.Remove(ed);
        LogicalChildren.Remove(ed);
        Focus();
        InvalidateVisual();
    }
}
