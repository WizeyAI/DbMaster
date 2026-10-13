using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DbMaster.Wpf.Controls;

/// <summary>
/// Grey hint text inside an empty TextBox (WPF has no placeholder). Usage: Placeholder.Text="…" in XAML or
/// box.Hint("…") in code.
/// </summary>
public static class Placeholder
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Placeholder),
        new PropertyMetadata(null, OnChanged));

    public static string? GetText(DependencyObject d) => (string?)d.GetValue(TextProperty);
    public static void SetText(DependencyObject d, string? value) => d.SetValue(TextProperty, value);

    public static TextBox Hint(this TextBox box, string? text) { SetText(box, text); return box; }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox box) return;
        box.Loaded -= Update;
        box.TextChanged -= Update;
        box.Loaded += Update;
        box.TextChanged += Update;
        Update(box, null!);
    }

    private static void Update(object sender, RoutedEventArgs e)
    {
        var box = (TextBox)sender;
        var layer = AdornerLayer.GetAdornerLayer(box);
        if (layer == null) return;
        var existing = layer.GetAdorners(box)?.OfType<HintAdorner>().FirstOrDefault();
        bool show = string.IsNullOrEmpty(box.Text) && !string.IsNullOrEmpty(GetText(box));
        if (show && existing == null) layer.Add(new HintAdorner(box));
        else if (!show && existing != null) layer.Remove(existing);
        else existing?.InvalidateVisual();
    }

    private sealed class HintAdorner : Adorner
    {
        public HintAdorner(TextBox box) : base(box) => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            var box = (TextBox)AdornedElement;
            var brush = box.TryFindResource("TextFaint") as Brush ?? Brushes.Gray;
            var ft = new FormattedText(GetText(box) ?? "", System.Globalization.CultureInfo.CurrentUICulture, box.FlowDirection,
                new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, box.ActualWidth - box.Padding.Left - box.Padding.Right - 6),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            double x = box.Padding.Left + box.BorderThickness.Left + 2;
            double y = box.TextWrapping == TextWrapping.NoWrap && !box.AcceptsReturn ? (box.ActualHeight - ft.Height) / 2 : box.Padding.Top + box.BorderThickness.Top + 1;
            dc.DrawText(ft, new Point(x, y));
        }
    }
}
