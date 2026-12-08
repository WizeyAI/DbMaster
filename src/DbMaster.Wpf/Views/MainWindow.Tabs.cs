using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

/// <summary>
/// Tab strips: one row that scrolls (slim scrollbar underneath, mouse wheel, active tab kept in view) or, when the
/// user prefers, tabs that wrap onto as many rows as needed.
/// </summary>
public partial class MainWindow
{
    private sealed record Strip(ScrollViewer Scroll, ItemsControl Items, ScrollBar Bar);
    private Strip[] _strips = Array.Empty<Strip>();
    private bool? _wrapApplied;

    private void InitTabStrips()
    {
        _strips = new[]
        {
            new Strip(PaneATabsScroll, PaneATabs, PaneATabsBar),
            new Strip(PaneBTabsScroll, PaneBTabs, PaneBTabsBar),
        };
        foreach (var s in _strips)
        {
            var strip = s;
            strip.Scroll.ScrollChanged += (_, _) => SyncBar(strip);
            strip.Bar.Scroll += (_, e) => strip.Scroll.ScrollToHorizontalOffset(e.NewValue);
            // a vertical wheel scrolls the tabs sideways
            strip.Scroll.PreviewMouseWheel += (_, e) =>
            {
                if (_wrapApplied == true) return;
                strip.Scroll.ScrollToHorizontalOffset(Math.Clamp(strip.Scroll.HorizontalOffset - e.Delta / 2.0, 0, strip.Scroll.ScrollableWidth));
                e.Handled = true;
            };
        }
        ApplyTabWrap();
        AppServices.SettingsChanged += ApplyTabWrap;
        Closed += (_, _) => AppServices.SettingsChanged -= ApplyTabWrap;
        DataContextChanged += (_, _) =>
        {
            if (DataContext is MainViewModel vm)
                vm.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(MainViewModel.ActiveDocument) && vm.ActiveDocument is { } d)
                        Dispatcher.BeginInvoke(() => RevealTab(d), DispatcherPriority.Loaded);
                };
        };
    }

    private void ApplyTabWrap()
    {
        bool wrap = AppServices.Settings.WrapTabs;
        if (_wrapApplied == wrap) return;
        _wrapApplied = wrap;
        foreach (var s in _strips)
        {
            var factory = new FrameworkElementFactory(wrap ? typeof(WrapPanel) : typeof(StackPanel));
            factory.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            s.Items.ItemsPanel = new ItemsPanelTemplate(factory);
            // Disabled gives the wrap panel the strip's width; Hidden lets one row scroll without an overlaid bar
            s.Scroll.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
            s.Scroll.ScrollToHorizontalOffset(0);
            SyncBar(s);
        }
    }

    private void SyncBar(Strip s)
    {
        double max = s.Scroll.ScrollableWidth;
        bool show = _wrapApplied != true && max > 0.5;
        s.Bar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        s.Bar.Minimum = 0;
        s.Bar.Maximum = max;
        s.Bar.ViewportSize = s.Scroll.ViewportWidth;
        s.Bar.LargeChange = s.Scroll.ViewportWidth;
        s.Bar.SmallChange = 40;
        s.Bar.Value = Math.Min(max, s.Scroll.HorizontalOffset);
    }

    /// <summary>Scrolls the strip so the given tab is fully visible.</summary>
    public void RevealTab(DocumentViewModel d)
    {
        if (_wrapApplied == true) return;
        foreach (var s in _strips)
        {
            if (s.Items.ItemContainerGenerator.ContainerFromItem(d) is not FrameworkElement c || !c.IsVisible) continue;
            var left = c.TranslatePoint(new Point(0, 0), s.Items).X;
            double right = left + c.ActualWidth, x = s.Scroll.HorizontalOffset, vw = s.Scroll.ViewportWidth;
            if (left < x) s.Scroll.ScrollToHorizontalOffset(left);
            else if (right > x + vw) s.Scroll.ScrollToHorizontalOffset(right - vw);
        }
    }

    /// <summary>For tests: the strip of a pane (0 or 1).</summary>
    public (ScrollViewer scroll, ScrollBar bar, ItemsControl items) TabStrip(int pane) => (_strips[pane].Scroll, _strips[pane].Bar, _strips[pane].Items);
}
