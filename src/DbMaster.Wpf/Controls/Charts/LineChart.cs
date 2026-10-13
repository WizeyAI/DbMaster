using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Controls.Charts;

public sealed class ChartSeries
{
    public string Name { get; init; } = "";
    /// <summary>Categorical slot (0-based) in the fixed palette order; identity, never rank.</summary>
    public int Slot { get; init; }
    public List<double> Values { get; } = new();
}

/// <summary>
/// Small live time-series chart: one y-axis with nice ticks, 2px lines, recessive grid, legend when there is more than
/// one series plus a direct label at each line's end, and a crosshair tooltip on hover.
/// </summary>
public sealed class LineChart : FrameworkElement
{
    // Reference categorical palette (light / dark steps), fixed order.
    private static readonly string[] Light = { "#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#6250d6", "#e34948" };
    private static readonly string[] Dark = { "#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#008300", "#9085e9", "#e66767" };

    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(LineChart),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender));
    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Unit { get; set; } = "";
    public int Capacity { get; set; } = 120;
    public double SampleSeconds { get; set; } = 2;
    public Func<double, string>? Format { get; set; }
    public List<ChartSeries> Series { get; } = new();

    private int _hover = -1;

    public LineChart()
    {
        ClipToBounds = true;
        MinHeight = 150;
        SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        Loaded += (_, _) => { Appearance.Changed -= OnAppearance; Appearance.Changed += OnAppearance; };
        Unloaded += (_, _) => Appearance.Changed -= OnAppearance;
    }

    private void OnAppearance() => InvalidateVisual();

    public void Push(params double[] values)
    {
        for (int i = 0; i < values.Length && i < Series.Count; i++)
        {
            var v = Series[i].Values;
            v.Add(values[i]);
            if (v.Count > Capacity) v.RemoveAt(0);
        }
        InvalidateVisual();
    }

    public void Clear()
    {
        foreach (var s in Series) s.Values.Clear();
        InvalidateVisual();
    }

    private Brush Res(string key, string fallback) => Frozen(TryFindResource(key) is Color c ? c : (Color)ColorConverter.ConvertFromString(fallback));

    private static Brush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Pen Pen(Brush b, double thickness, DashStyle? dash = null, bool round = false)
    {
        var p = new Pen(b, thickness);
        if (dash != null) p.DashStyle = dash;
        if (round) { p.StartLineCap = p.EndLineCap = PenLineCap.Round; p.LineJoin = PenLineJoin.Round; }
        p.Freeze();
        return p;
    }

    private static Brush SeriesBrush(int slot) => Icons.Brush((Appearance.IsDark ? Dark : Light)[((slot % 8) + 8) % 8]);

    private FormattedText T(string s, Brush b, double size = 11, bool semiBold = false)
    {
        var family = TryFindResource("UiFont") as FontFamily ?? new FontFamily("Segoe UI");
        var face = new Typeface(family, FontStyles.Normal, semiBold ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
        return new FormattedText(s, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, face, size, b, null, TextFormattingMode.Display,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
    }

    public string Fmt(double v) => Format?.Invoke(v) ?? (Math.Abs(v) >= 1_000_000 ? (v / 1_000_000).ToString("0.#", CultureInfo.InvariantCulture) + "M"
        : Math.Abs(v) >= 10_000 ? (v / 1000).ToString("0.#", CultureInfo.InvariantCulture) + "k"
        : Math.Abs(v) >= 100 ? v.ToString("0", CultureInfo.InvariantCulture) : v.ToString("0.#", CultureInfo.InvariantCulture)) + Unit;

    private static double NiceStep(double range, int ticks)
    {
        var raw = range / ticks;
        var mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        var norm = raw / mag;
        return (norm < 1.5 ? 1 : norm < 3 ? 2 : norm < 7 ? 5 : 10) * mag;
    }

    protected override void OnRender(DrawingContext ctx)
    {
        double bw = ActualWidth, bh = ActualHeight;
        if (bw < 2 || bh < 2) return;
        var surface = Res("Bg1Color", "#1B1E25");
        var border = Res("BorderColor", "#2C313C");
        var text = Res("TextColor", "#E5E8EE");
        var dim = Res("TextDimColor", "#9AA3B2");
        var faint = Res("TextFaintColor", "#6B7383");
        var grid = Pen(Res("GridLineColor", "#252A33"), 1);
        var borderPen = Pen(border, 1);
        ctx.DrawRoundedRectangle(surface, borderPen, new Rect(0.5, 0.5, bw - 1, bh - 1), 8, 8);

        // Title and legend
        ctx.DrawText(T(Title ?? "", text, 12.5, semiBold: true), new Point(14, 10));
        if (Series.Count > 1)
        {
            double lx = bw - 12;
            for (int i = Series.Count - 1; i >= 0; i--)
            {
                var label = T(Series[i].Name, dim, 11);
                lx -= label.Width;
                ctx.DrawText(label, new Point(lx, 12));
                lx -= 14;
                ctx.DrawRoundedRectangle(SeriesBrush(Series[i].Slot), null, new Rect(lx, 15, 10, 3), 1.5, 1.5);
                lx -= 10;
            }
        }

        var plot = new Rect(48, 38, Math.Max(10, bw - 48 - 56), Math.Max(10, bh - 38 - 26));
        int n = Series.Count == 0 ? 0 : Series.Max(s => s.Values.Count);
        double max = 0;
        foreach (var s in Series) foreach (var v in s.Values) if (v > max) max = v;
        if (max <= 0 || double.IsNaN(max) || double.IsInfinity(max)) max = 1;
        var step = NiceStep(max, 4);
        var top = Math.Ceiling(max / step) * step;
        for (double y = 0; y <= top + step / 2; y += step)
        {
            var py = plot.Bottom - y / top * plot.Height;
            ctx.DrawLine(grid, new Point(plot.Left, Math.Floor(py) + 0.5), new Point(plot.Right, Math.Floor(py) + 0.5));
            var lab = T(Fmt(y), faint, 10.5);
            ctx.DrawText(lab, new Point(plot.Left - 8 - lab.Width, py - lab.Height / 2));
        }
        var secs = Capacity * SampleSeconds;
        ctx.DrawText(T(secs >= 120 ? $"-{secs / 60:0}m" : $"-{secs:0}s", faint, 10.5), new Point(plot.Left, plot.Bottom + 6));
        var now = T("now", faint, 10.5);
        ctx.DrawText(now, new Point(plot.Right - now.Width, plot.Bottom + 6));
        if (n < 2 || Capacity < 2) return;

        double X(int i, int count) => plot.Right - (count - 1 - i) * (plot.Width / (Capacity - 1));
        double Y(double v) => plot.Bottom - Math.Max(0, v) / top * plot.Height;

        ctx.PushClip(new RectangleGeometry(new Rect(0, 0, bw, bh)));
        foreach (var s in Series)
        {
            var vals = s.Values;
            if (vals.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(0, vals.Count), Y(vals[0])), false, false);
                for (int i = 1; i < vals.Count; i++) g.LineTo(new Point(X(i, vals.Count), Y(vals[i])), true, true);
            }
            geo.Freeze();
            ctx.DrawGeometry(null, Pen(SeriesBrush(s.Slot), 2, round: true), geo);
        }
        // direct labels at the line ends (text ink, colored marker beside it)
        var ring = Pen(surface, 2);
        var placed = new List<double>();
        foreach (var s in Series.OrderByDescending(s => s.Values.LastOrDefault()))
        {
            if (s.Values.Count == 0) continue;
            var y = Y(s.Values[^1]);
            foreach (var p in placed) if (Math.Abs(p - y) < 13) y = p + 13;
            placed.Add(y);
            ctx.DrawEllipse(SeriesBrush(s.Slot), ring, new Point(plot.Right, Y(s.Values[^1])), 4, 4);
            var lab = T(Fmt(s.Values[^1]), text, 11, semiBold: true);
            ctx.DrawText(lab, new Point(plot.Right + 8, y - lab.Height / 2));
        }

        // hover crosshair + tooltip
        if (_hover >= 0)
        {
            var count = n;
            var idx = Math.Clamp(_hover, 0, count - 1);
            var hx = X(idx, count);
            ctx.DrawLine(Pen(dim, 1, new DashStyle(new double[] { 3, 3 }, 0)), new Point(hx, plot.Top), new Point(hx, plot.Bottom));
            var lines = new List<(FormattedText, Brush?)> { (T($"{(count - 1 - idx) * SampleSeconds:0}s ago", dim, 11), null) };
            foreach (var s in Series)
            {
                if (idx >= s.Values.Count) continue;
                lines.Add((T($"{s.Name}  {Fmt(s.Values[idx])}", text, 11.5), SeriesBrush(s.Slot)));
                ctx.DrawEllipse(SeriesBrush(s.Slot), ring, new Point(hx, Y(s.Values[idx])), 4, 4);
            }
            double w = lines.Max(l => l.Item1.Width) + 30, h = lines.Sum(l => l.Item1.Height + 2) + 12;
            double tx = hx + 12 + w > bw ? hx - 12 - w : hx + 12;
            var box = new Rect(tx, plot.Top + 4, w, h);
            ctx.DrawRoundedRectangle(Res("Bg2Color", "#22262F"), borderPen, box, 6, 6);
            double ty = box.Top + 6;
            foreach (var (layout, brush) in lines)
            {
                if (brush != null) ctx.DrawRoundedRectangle(brush, null, new Rect(box.Left + 10, ty + layout.Height / 2 - 1.5, 8, 3), 1.5, 1.5);
                ctx.DrawText(layout, new Point(box.Left + 22, ty));
                ty += layout.Height + 2;
            }
        }
        ctx.Pop();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var count = Series.Count == 0 ? 0 : Series.Max(s => s.Values.Count);
        if (count < 2 || Capacity < 2) return;
        var plotRight = ActualWidth - 56;
        var plotWidth = Math.Max(10, ActualWidth - 48 - 56);
        var x = e.GetPosition(this).X;
        var stepsFromEnd = (int)Math.Round((plotRight - x) / (plotWidth / (Capacity - 1)));
        var idx = count - 1 - stepsFromEnd;
        var hover = idx < 0 || x < 48 || x > plotRight + 10 ? -1 : idx;
        if (hover == _hover) return;
        _hover = hover;
        InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        InvalidateVisual();
    }
}
