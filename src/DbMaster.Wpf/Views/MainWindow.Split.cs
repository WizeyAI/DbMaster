using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

/// <summary>
/// Split editor hosting. Each document has one long-lived wrapper; moving a tab to the other pane moves the wrapper,
/// so editors, results and scroll positions survive.
/// </summary>
public partial class MainWindow
{
    private readonly Dictionary<DocumentViewModel, Border> _wrappers = new();
    private static readonly ViewLocator Views = new();
    private MainViewModel? _splitVm;

    private void InitSplit()
    {
        DataContextChanged += (_, _) => AttachSplit(DataContext as MainViewModel);
        PaneAHost.AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _splitVm?.FocusPane(0)), handledEventsToo: true);
        PaneBHost.AddHandler(PreviewMouseDownEvent, new MouseButtonEventHandler((_, _) => _splitVm?.FocusPane(1)), handledEventsToo: true);
        // Pane focus follows clicks, tab selection and F6, not raw keyboard focus: moving a view between panes shifts
        // keyboard focus on its own, and following that would bounce the active tab back and forth.
        PaneSplitter.DragCompleted += (_, _) => CaptureRatio();
    }

    private void AttachSplit(MainViewModel? vm)
    {
        if (_splitVm != null)
        {
            _splitVm.PanesChanged -= Rehost;
            _splitVm.PropertyChanged -= OnSplitVm;
        }
        _splitVm = vm;
        if (vm == null) return;
        vm.PanesChanged += Rehost;
        vm.PropertyChanged += OnSplitVm;
        LayoutPanes();
        Rehost();
    }

    private void OnSplitVm(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.IsSplit) or nameof(MainViewModel.SplitDown) or nameof(MainViewModel.SplitRatio):
                LayoutPanes();
                Rehost();
                break;
            case nameof(MainViewModel.FocusedPane):
                UpdateFocusMarks();
                break;
        }
    }

    /// <summary>The pane host a document's view currently lives in (tests and diagnostics).</summary>
    public Panel? HostOf(DocumentViewModel doc) => _wrappers.TryGetValue(doc, out var w) ? w.Parent as Panel : null;

    private void Rehost()
    {
        var vm = _splitVm;
        if (vm == null) return;
        foreach (var doc in vm.Documents)
        {
            if (!_wrappers.TryGetValue(doc, out var w))
            {
                // The view is built on first show and hosted directly (not through a data template), so moving it to the
                // other pane keeps the same instance. Hidden documents are collapsed: no layout or rendering cost.
                w = new Border { DataContext = doc };
                w.SetBinding(VisibilityProperty, new Binding(nameof(DocumentViewModel.IsShown)) { Source = doc, Converter = Converters.Visible });
                var wrapper = w;
                void EnsureView() { if (wrapper.Child == null && doc.IsShown && _wrappers.ContainsKey(doc)) wrapper.Child = Views.Build(doc); }
                doc.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(DocumentViewModel.IsShown)) EnsureView(); };
                _wrappers[doc] = w;
                EnsureView();
            }
            var target = vm.IsSplit && doc.Pane == 1 ? PaneBHost : PaneAHost;
            if (w.Parent == target) continue;
            (w.Parent as Panel)?.Children.Remove(w);
            target.Children.Add(w);
        }
        foreach (var gone in _wrappers.Keys.Where(d => !vm.Documents.Contains(d)).ToList())
        {
            var w = _wrappers[gone];
            (w.Parent as Panel)?.Children.Remove(w);
            w.Child = null;
            BindingOperations.ClearAllBindings(w);
            _wrappers.Remove(gone);
        }
        UpdateFocusMarks();
    }

    private void LayoutPanes()
    {
        var vm = _splitVm;
        if (vm == null) return;
        var g = EditorArea;
        g.ColumnDefinitions.Clear();
        g.RowDefinitions.Clear();
        foreach (UIElement c in new UIElement[] { PaneA, PaneSplitter, PaneB }) { Grid.SetRow(c, 0); Grid.SetColumn(c, 0); }
        if (vm.IsSplit)
        {
            var r = Math.Clamp(vm.SplitRatio, 0.15, 0.85);
            var first = new GridLength(r, GridUnitType.Star);
            var second = new GridLength(1 - r, GridUnitType.Star);
            if (vm.SplitDown)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = first, MinHeight = 120 });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = second, MinHeight = 120 });
                Grid.SetRow(PaneSplitter, 1);
                Grid.SetRow(PaneB, 2);
                PaneSplitter.ResizeDirection = GridResizeDirection.Rows;
                PaneSplitter.Width = double.NaN;
                PaneSplitter.Height = 6;
                PaneSplitter.Cursor = Cursors.SizeNS;
            }
            else
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = first, MinWidth = 240 });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = second, MinWidth = 240 });
                Grid.SetColumn(PaneSplitter, 1);
                Grid.SetColumn(PaneB, 2);
                PaneSplitter.ResizeDirection = GridResizeDirection.Columns;
                PaneSplitter.Height = double.NaN;
                PaneSplitter.Width = 6;
                PaneSplitter.Cursor = Cursors.SizeWE;
            }
        }
        Grid.SetColumnSpan(WelcomeArea, Math.Max(1, g.ColumnDefinitions.Count));
        Grid.SetRowSpan(WelcomeArea, Math.Max(1, g.RowDefinitions.Count));
        Grid.SetColumnSpan(PaneA, 1);
        Grid.SetRowSpan(PaneA, 1);
    }

    private void CaptureRatio()
    {
        var vm = _splitVm;
        if (vm == null || !vm.IsSplit) return;
        double a, b;
        if (vm.SplitDown) { a = EditorArea.RowDefinitions[0].ActualHeight; b = EditorArea.RowDefinitions[2].ActualHeight; }
        else { a = EditorArea.ColumnDefinitions[0].ActualWidth; b = EditorArea.ColumnDefinitions[2].ActualWidth; }
        if (a + b > 0) vm.SplitRatio = Math.Round(a / (a + b), 3);
    }

    private void UpdateFocusMarks()
    {
        var vm = _splitVm;
        PaneAFocus.Visibility = vm?.IsSplit == true && vm.FocusedPane == 0 ? Visibility.Visible : Visibility.Collapsed;
        PaneBFocus.Visibility = vm?.IsSplit == true && vm.FocusedPane == 1 ? Visibility.Visible : Visibility.Collapsed;
    }
}
