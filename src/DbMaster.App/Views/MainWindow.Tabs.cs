using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

/// <summary>
/// Tab strips: one row that scrolls (slim scrollbar underneath, mouse wheel, active tab kept in view) or, when
/// the user prefers, tabs that wrap onto as many rows as needed.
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
            strip.Scroll.SizeChanged += (_, _) => SyncBar(strip);
            strip.Bar.Scroll += (_, e) => strip.Scroll.Offset = new Vector(e.NewValue, 0);
            // a vertical wheel scrolls the tabs sideways
            strip.Scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
            {
                if (_wrapApplied == true) return;
                var d = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
                strip.Scroll.Offset = new Vector(Math.Clamp(strip.Scroll.Offset.X - d * 60, 0, Math.Max(0, strip.Scroll.Extent.Width - strip.Scroll.Viewport.Width)), 0);
                e.Handled = true;
            }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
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
                        Dispatcher.UIThread.Post(() => RevealTab(d), DispatcherPriority.Loaded);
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
            s.Items.ItemsPanel = wrap
                ? new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Avalonia.Layout.Orientation.Horizontal })
                : new FuncTemplate<Panel?>(() => new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal });
            // Disabled gives the wrap panel the strip's width; Hidden lets one row scroll without an overlaid bar
            s.Scroll.HorizontalScrollBarVisibility = wrap ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;
            s.Scroll.Offset = default;
            SyncBar(s);
        }
    }

    private void SyncBar(Strip s)
    {
        double max = Math.Max(0, s.Scroll.Extent.Width - s.Scroll.Viewport.Width);
        bool show = _wrapApplied != true && max > 0.5;
        s.Bar.IsVisible = show;
        if (!show) return;
        s.Bar.Minimum = 0;
        s.Bar.Maximum = max;
        s.Bar.ViewportSize = s.Scroll.Viewport.Width;
        s.Bar.Value = Math.Min(max, s.Scroll.Offset.X);
    }

    /// <summary>Scrolls the strip so the given tab is fully visible.</summary>
    public void RevealTab(DocumentViewModel d)
    {
        if (_wrapApplied == true) return;
        foreach (var s in _strips)
        {
            if (s.Items.ContainerFromItem(d) is not Control c || !c.IsVisible) continue;
            var p = c.TranslatePoint(new Point(0, 0), s.Items);
            if (p == null) continue;
            double left = p.Value.X, right = left + c.Bounds.Width, x = s.Scroll.Offset.X, vw = s.Scroll.Viewport.Width;
            if (left < x) s.Scroll.Offset = new Vector(left, 0);
            else if (right > x + vw) s.Scroll.Offset = new Vector(right - vw, 0);
        }
    }

    /// <summary>For tests: the strip of a pane (0 or 1).</summary>
    public (ScrollViewer scroll, ScrollBar bar, ItemsControl items) TabStrip(int pane) => (_strips[pane].Scroll, _strips[pane].Bar, _strips[pane].Items);
}
