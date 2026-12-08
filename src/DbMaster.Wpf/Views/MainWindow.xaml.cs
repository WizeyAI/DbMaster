using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

public partial class MainWindow : Window
{
    /// <summary>Toolbar buttons contributed by feature modules (admin, tools...).</summary>
    public static ObservableCollection<ToolbarItem> ToolbarExtensions { get; } = new();
    private bool _closing;
    private MainViewModel? _vm;

    public MainWindow()
    {
        InitializeComponent();
        InitSplit();
        InitTabStrips();
        InitMenu();
        DataContextChanged += (_, _) => AttachVm(DataContext as MainViewModel);
        AppServices.SettingsChanged += ApplyKeymap;
        Closed += (_, _) => AppServices.SettingsChanged -= ApplyKeymap;
        Closing += OnClosing;
        ExplorerColumn.Width = new GridLength(Math.Clamp(AppServices.Settings.ExplorerWidth, 180, 900));
    }

    /// <summary>
    /// Closing: the first request is cancelled while the session is saved and the connections are closed, then the
    /// window is closed for real. That second Close is posted to the dispatcher, never called from inside this
    /// handler: WPF refuses a Close while a Closing event is still being raised, and a shutdown that completes
    /// synchronously (nothing open) would otherwise hit exactly that.
    /// </summary>
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_closing || DataContext is not MainViewModel vm) return;
        e.Cancel = true;
        _closing = true;
        if (ExplorerColumn.ActualWidth > 0) AppServices.Settings.ExplorerWidth = Math.Round(ExplorerColumn.ActualWidth);
        try { AppServices.Settings.Save(); } catch { /* not fatal */ }
        try
        {
            // a server that stopped answering must not keep the window open: give the shutdown a few seconds
            await Task.WhenAny(vm.ShutdownAsync(), Task.Delay(TimeSpan.FromSeconds(6)));
        }
        catch (Exception ex) { App.Log(ex); }
        await Dispatcher.InvokeAsync(() => { try { Close(); } catch (Exception ex) { App.Log(ex); } }, DispatcherPriority.Background);
    }

    private void AttachVm(MainViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = vm;
        ApplyKeymap();
        if (vm == null) return;
        vm.PropertyChanged += OnVmPropertyChanged;
        ApplyExplorerVisible();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsExplorerVisible)) ApplyExplorerVisible();
    }

    private GridLength _explorerWidth = new(290);

    /// <summary>Ctrl+B: the explorer column collapses entirely and comes back at the width it had.</summary>
    private void ApplyExplorerVisible()
    {
        bool show = _vm?.IsExplorerVisible != false;
        if (show == (ExplorerPane.Visibility == Visibility.Visible)) return;
        if (!show)
        {
            _explorerWidth = ExplorerColumn.Width;
            ExplorerColumn.MinWidth = 0;
            ExplorerColumn.Width = new GridLength(0);
        }
        else
        {
            ExplorerColumn.Width = _explorerWidth;
            ExplorerColumn.MinWidth = 180;
        }
        ExplorerPane.Visibility = UiKit.Vis(show);
        ExplorerSplitter.Visibility = UiKit.Vis(show);
    }

    private void ApplyKeymap()
    {
        if (DataContext is MainViewModel vm) Keymap.Apply(this, vm);
    }

    private void OnToolbarItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ToolbarItem item } && DataContext is MainViewModel vm) item.Click?.Invoke(vm);
    }

    // ------------------------------------------------------------------ tabs

    private static DocumentViewModel? DocOf(object sender) => (sender as FrameworkElement)?.Tag as DocumentViewModel;

    private void OnTabPressed(object sender, MouseButtonEventArgs e)
    {
        if (DocOf(sender) is not { } doc || DataContext is not MainViewModel vm) return;
        if (e.ChangedButton is MouseButton.Left or MouseButton.Right) vm.ActiveDocument = doc;
    }

    private void OnTabReleased(object sender, MouseButtonEventArgs e)
    {
        if (DocOf(sender) is not { } doc || DataContext is not MainViewModel vm) return;
        if (e.ChangedButton == MouseButton.Middle) { _ = vm.CloseDocumentAsync(doc); e.Handled = true; }
    }

    private void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (DocOf(sender) is { } doc && DataContext is MainViewModel vm) _ = vm.CloseDocumentAsync(doc);
        e.Handled = true;
    }

    /// <summary>Tab menu, built when it opens (a WPF context menu does not inherit the window's data context).</summary>
    private void OnTabContextMenu(object sender, MouseButtonEventArgs e)
    {
        if (DocOf(sender) is not { } doc || DataContext is not MainViewModel vm) return;
        var menu = new ContextMenu();
        MenuItem Item(string header, Action run, string? gesture = null, bool enabled = true)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "", IsEnabled = enabled };
            mi.Click += (_, _) => run();
            menu.Items.Add(mi);
            return mi;
        }
        Item("Close", () => _ = vm.CloseDocumentAsync(doc), "Ctrl+W");
        Item("Close others", () => vm.CloseOthersCommand.Execute(doc));
        Item("Close all", () => vm.CloseAllCommand.Execute(null));
        menu.Items.Add(new Separator());
        Item("Move to other pane", () => vm.MoveToOtherPaneCommand.Execute(doc));
        Item("Split right", () => vm.SplitRightCommand.Execute(null), "Ctrl+\\");
        Item("Split down", () => vm.SplitDownwardCommand.Execute(null));
        if (vm.IsSplit) Item("Close split", () => vm.Unsplit());
        menu.Items.Add(new Separator());
        var pin = Item(doc.IsPinned ? "Unpin tab" : "Pin tab", () => doc.IsPinned = !doc.IsPinned);
        pin.IsCheckable = false;
        menu.PlacementTarget = (UIElement)sender;
        menu.IsOpen = true;
        e.Handled = true;
    }
}
