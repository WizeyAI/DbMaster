using System.Windows;
using System.Windows.Controls;

namespace DbMaster.Wpf.Controls;

/// <summary>A stack panel with a gap between children (WPF's StackPanel has no spacing). Collapsed children take no gap.</summary>
public class Stack : Panel
{
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(nameof(Orientation), typeof(Orientation), typeof(Stack),
        new FrameworkPropertyMetadata(Orientation.Vertical, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(nameof(Spacing), typeof(double), typeof(Stack),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    public double Spacing { get => (double)GetValue(SpacingProperty); set => SetValue(SpacingProperty, value); }

    protected override Size MeasureOverride(Size available)
    {
        bool h = Orientation == Orientation.Horizontal;
        var child = h ? new Size(double.PositiveInfinity, available.Height) : new Size(available.Width, double.PositiveInfinity);
        double main = 0, cross = 0;
        int n = 0;
        foreach (UIElement c in InternalChildren)
        {
            if (c == null) continue;
            c.Measure(child);
            if (c.Visibility == Visibility.Collapsed) continue;
            var d = c.DesiredSize;
            main += h ? d.Width : d.Height;
            cross = Math.Max(cross, h ? d.Height : d.Width);
            n++;
        }
        if (n > 1) main += Spacing * (n - 1);
        return h ? new Size(main, cross) : new Size(cross, main);
    }

    protected override Size ArrangeOverride(Size final)
    {
        bool h = Orientation == Orientation.Horizontal;
        double pos = 0;
        bool first = true;
        foreach (UIElement c in InternalChildren)
        {
            if (c == null || c.Visibility == Visibility.Collapsed) continue;
            if (!first) pos += Spacing;
            first = false;
            var d = c.DesiredSize;
            if (h) { c.Arrange(new Rect(pos, 0, d.Width, final.Height)); pos += d.Width; }
            else { c.Arrange(new Rect(0, pos, final.Width, d.Height)); pos += d.Height; }
        }
        return final;
    }
}
