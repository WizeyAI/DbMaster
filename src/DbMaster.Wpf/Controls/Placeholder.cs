using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace DbMaster.Wpf.Controls;

/// <summary>
/// Grey hint text inside an empty TextBox or PasswordBox (WPF has no placeholder). Usage: Placeholder.Text="…" in
/// XAML or box.Hint("…") in code.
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
        if (d is not Control box) return;
        box.Loaded -= Update;
        box.IsVisibleChanged -= OnVisibleChanged;
        box.Loaded += Update;
        box.IsVisibleChanged += OnVisibleChanged;
        if (box is TextBox t) { t.TextChanged -= Update; t.TextChanged += Update; }
        else if (box is PasswordBox p) { p.PasswordChanged -= Update; p.PasswordChanged += Update; }
        Update(box, null!);
    }

    private static void OnVisibleChanged(object sender, DependencyPropertyChangedEventArgs e) => Update(sender, null!);

    private static bool IsEmpty(Control box) => box switch
    {
        TextBox t => string.IsNullOrEmpty(t.Text),
        PasswordBox p => p.Password.Length == 0,
        _ => false,
    };

    private static void Update(object sender, RoutedEventArgs e)
    {
        var box = (Control)sender;
        var layer = AdornerLayer.GetAdornerLayer(box);
        if (layer == null) return;
        var existing = layer.GetAdorners(box)?.OfType<HintAdorner>().FirstOrDefault();
        // a hidden box (other tab, collapsed panel) takes its hint with it
        bool show = box.IsVisible && IsEmpty(box) && !string.IsNullOrEmpty(GetText(box));
        if (show && existing == null) layer.Add(new HintAdorner(box));
        else if (!show && existing != null) layer.Remove(existing);
        else existing?.InvalidateVisual();
    }

    private sealed class HintAdorner : Adorner
    {
        public HintAdorner(Control box) : base(box) => IsHitTestVisible = false;

        protected override void OnRender(DrawingContext dc)
        {
            var box = (Control)AdornedElement;
            bool multiline = box is TextBox { AcceptsReturn: true } or TextBox { TextWrapping: not TextWrapping.NoWrap };
            var brush = box.TryFindResource("TextFaint") as Brush ?? Brushes.Gray;
            var ft = new FormattedText(GetText(box) ?? "", System.Globalization.CultureInfo.CurrentUICulture, box.FlowDirection,
                new Typeface(box.FontFamily, box.FontStyle, box.FontWeight, box.FontStretch), box.FontSize, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            {
                MaxTextWidth = Math.Max(1, box.ActualWidth - box.Padding.Left - box.Padding.Right - 6),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            double x = box.Padding.Left + box.BorderThickness.Left + 2;
            double y = !multiline ? (box.ActualHeight - ft.Height) / 2 : box.Padding.Top + box.BorderThickness.Top + 1;
            dc.DrawText(ft, new Point(x, y));
        }
    }
}
