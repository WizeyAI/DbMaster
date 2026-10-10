using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;

namespace DbMaster.App.Controls.Charts;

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
public sealed class LineChart : Control
{
    // Reference categorical palette (light / dark steps), fixed order.
    private static readonly string[] Light = { "#2a78d6", "#eb6834", "#1baf7a", "#eda100", "#e87ba4", "#008300", "#6250d6", "#e34948" };
    private static readonly string[] Dark = { "#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#008300", "#9085e9", "#e66767" };

    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<LineChart, string>(nameof(Title), "");
    public string Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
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
    }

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

    private IImmutableSolidColorBrush Res(string key, string fallback) =>
        this.TryFindResource(key, ActualThemeVariant, out var v) && v is Color c ? new ImmutableSolidColorBrush(c) : new ImmutableSolidColorBrush(Color.Parse(fallback));

    private IImmutableSolidColorBrush SeriesBrush(int slot) => new ImmutableSolidColorBrush(Color.Parse((ActualThemeVariant == ThemeVariant.Dark ? Dark : Light)[slot % 8]));

    private TextLayout T(string s, IBrush b, double size = 11, FontWeight w = FontWeight.Normal) =>
        new(s, new Typeface(this.TryFindResource("UiFont", out var f) && f is FontFamily ff ? ff : FontFamily.Default, FontStyle.Normal, w), size, b);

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

    public override void Render(DrawingContext ctx)
    {
        var b = Bounds;
        var surface = Res("Bg1Color", "#1B1E25");
        var border = Res("BorderColor", "#2C313C");
        var text = Res("TextColor", "#E5E8EE");
        var dim = Res("TextDimColor", "#9AA3B2");
        var faint = Res("TextFaintColor", "#6B7383");
        var grid = new ImmutablePen(Res("GridLineColor", "#252A33"), 1);
        ctx.DrawRectangle(surface, new ImmutablePen(border, 1), new RoundedRect(new Rect(b.Size).Deflate(0.5), 8));

        // Title and legend
        T(Title, text, 12.5, FontWeight.SemiBold).Draw(ctx, new Point(14, 10));
        if (Series.Count > 1)
        {
            double lx = b.Width - 12;
            for (int i = Series.Count - 1; i >= 0; i--)
            {
                var label = T(Series[i].Name, dim, 11);
                lx -= label.Width;
                label.Draw(ctx, new Point(lx, 12));
                lx -= 14;
                ctx.DrawRectangle(SeriesBrush(Series[i].Slot), null, new RoundedRect(new Rect(lx, 15, 10, 3), 1.5));
                lx -= 10;
            }
        }

        var plot = new Rect(48, 38, Math.Max(10, b.Width - 48 - 56), Math.Max(10, b.Height - 38 - 26));
        int n = Series.Count == 0 ? 0 : Series.Max(s => s.Values.Count);
        double max = 0;
        foreach (var s in Series) foreach (var v in s.Values) if (v > max) max = v;
        if (max <= 0) max = 1;
        var step = NiceStep(max, 4);
        var top = Math.Ceiling(max / step) * step;
        for (double y = 0; y <= top + step / 2; y += step)
        {
            var py = plot.Bottom - y / top * plot.Height;
            ctx.DrawLine(grid, new Point(plot.Left, Math.Floor(py) + 0.5), new Point(plot.Right, Math.Floor(py) + 0.5));
            var lab = T(Fmt(y), faint, 10.5);
            lab.Draw(ctx, new Point(plot.Left - 8 - lab.Width, py - lab.Height / 2));
        }
        var secs = Capacity * SampleSeconds;
        T(secs >= 120 ? $"-{secs / 60:0}m" : $"-{secs:0}s", faint, 10.5).Draw(ctx, new Point(plot.Left, plot.Bottom + 6));
        var now = T("now", faint, 10.5);
        now.Draw(ctx, new Point(plot.Right - now.Width, plot.Bottom + 6));
        if (n < 2) return;

        double X(int i, int count) => plot.Right - (count - 1 - i) * (plot.Width / (Capacity - 1));
        double Y(double v) => plot.Bottom - Math.Max(0, v) / top * plot.Height;

        foreach (var s in Series)
        {
            var vals = s.Values;
            if (vals.Count < 2) continue;
            var geo = new StreamGeometry();
            using (var g = geo.Open())
            {
                g.BeginFigure(new Point(X(0, vals.Count), Y(vals[0])), false);
                for (int i = 1; i < vals.Count; i++) g.LineTo(new Point(X(i, vals.Count), Y(vals[i])));
                g.EndFigure(false);
            }
            ctx.DrawGeometry(null, new ImmutablePen(SeriesBrush(s.Slot), 2, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round), geo);
        }
        // direct labels at the line ends (text ink, colored marker beside it)
        var placed = new List<double>();
        foreach (var s in Series.OrderByDescending(s => s.Values.LastOrDefault()))
        {
            if (s.Values.Count == 0) continue;
            var y = Y(s.Values[^1]);
            foreach (var p in placed) if (Math.Abs(p - y) < 13) y = p + 13;
            placed.Add(y);
            ctx.DrawEllipse(SeriesBrush(s.Slot), new ImmutablePen(surface, 2), new Point(plot.Right, Y(s.Values[^1])), 4, 4);
            var lab = T(Fmt(s.Values[^1]), text, 11, FontWeight.SemiBold);
            lab.Draw(ctx, new Point(plot.Right + 8, y - lab.Height / 2));
        }

        // hover crosshair + tooltip
        if (_hover >= 0)
        {
            var count = Series.Max(s => s.Values.Count);
            var idx = Math.Clamp(_hover, 0, count - 1);
            var hx = X(idx, count);
            ctx.DrawLine(new ImmutablePen(dim, 1, new ImmutableDashStyle(new double[] { 3, 3 }, 0)), new Point(hx, plot.Top), new Point(hx, plot.Bottom));
            var lines = new List<(TextLayout, IBrush?)> { (T($"{(count - 1 - idx) * SampleSeconds:0}s ago", dim, 11), null) };
            foreach (var s in Series)
            {
                if (idx >= s.Values.Count) continue;
                lines.Add((T($"{s.Name}  {Fmt(s.Values[idx])}", text, 11.5), SeriesBrush(s.Slot)));
                ctx.DrawEllipse(SeriesBrush(s.Slot), new ImmutablePen(surface, 2), new Point(hx, Y(s.Values[idx])), 4, 4);
            }
            double w = lines.Max(l => l.Item1.Width) + 30, h = lines.Sum(l => l.Item1.Height + 2) + 12;
            double tx = hx + 12 + w > b.Width ? hx - 12 - w : hx + 12;
            var box = new Rect(tx, plot.Top + 4, w, h);
            ctx.DrawRectangle(Res("Bg2Color", "#22262F"), new ImmutablePen(border, 1), new RoundedRect(box, 6));
            double ty = box.Top + 6;
            foreach (var (layout, brush) in lines)
            {
                if (brush != null) ctx.DrawRectangle(brush, null, new RoundedRect(new Rect(box.Left + 10, ty + layout.Height / 2 - 1.5, 8, 3), 1.5));
                layout.Draw(ctx, new Point(box.Left + 22, ty));
                ty += layout.Height + 2;
            }
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var count = Series.Count == 0 ? 0 : Series.Max(s => s.Values.Count);
        if (count < 2) return;
        var plotRight = Bounds.Width - 56;
        var plotWidth = Math.Max(10, Bounds.Width - 48 - 56);
        var x = e.GetPosition(this).X;
        var stepsFromEnd = (int)Math.Round((plotRight - x) / (plotWidth / (Capacity - 1)));
        var idx = count - 1 - stepsFromEnd;
        _hover = idx < 0 || x < 48 || x > plotRight + 10 ? -1 : idx;
        InvalidateVisual();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hover = -1;
        InvalidateVisual();
    }
}
