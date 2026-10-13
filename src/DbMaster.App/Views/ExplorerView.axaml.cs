using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView()
    {
        InitializeComponent();
        // Right-click: remember the row under the press (the list item selects it and marks the press handled),
        // then open the menu on release. Both handlers see handled events too, so a list item template that
        // consumes the right button cannot swallow the menu; ContextRequested (below) covers the keyboard.
        Tree.AddHandler(PointerPressedEvent, (_, e) =>
        {
            var props = e.GetCurrentPoint(Tree).Properties;
            _rightPressed = props.IsRightButtonPressed ? NodeOf(e.Source) : null;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
        Tree.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            var node = _rightPressed;
            _rightPressed = null;
            if (e.InitialPressMouseButton != MouseButton.Right && node == null) return;
            if (OpenMenu(node ?? NodeOf(e.Source), atPointer: true)) e.Handled = true;
        }, RoutingStrategies.Bubble, handledEventsToo: true);
    }

    private ExplorerNode? _rightPressed;

    /// <summary>The tree row a pointer event came from (any element inside a row carries the row's node).</summary>
    private static ExplorerNode? NodeOf(object? source) =>
        source is Visual v ? (v as Control)?.DataContext as ExplorerNode ?? v.FindAncestorOfType<ListBoxItem>()?.DataContext as ExplorerNode : null;

    private ExplorerViewModel? Vm => DataContext as ExplorerViewModel;

    private void OnChevronPressed(object? sender, PointerPressedEventArgs e)
    {
        // only the left button expands; a right-click on the arrow opens the row's menu like anywhere else
        if (sender is Control { DataContext: ExplorerNode n } c && Vm != null && e.GetCurrentPoint(c).Properties.IsLeftButtonPressed)
        {
            _ = Vm.ToggleAsync(n);
            e.Handled = true;
        }
    }

    private async void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Vm?.Selected is { } n) await ExplorerActions.DefaultAsync(n, Vm.Main);
    }

    private async void OnTreeKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = Vm;
        if (vm?.Selected is not { } n) return;
        switch (e.Key)
        {
            case Key.Enter:
                await ExplorerActions.DefaultAsync(n, vm.Main);
                e.Handled = true;
                break;
            case Key.Right when !n.IsExpanded && n.CanExpand:
                await vm.ExpandAsync(n);
                e.Handled = true;
                break;
            case Key.Left when n.IsExpanded:
                vm.Collapse(n);
                e.Handled = true;
                break;
            case Key.Left when n.Parent != null:
                vm.Selected = n.Parent;
                e.Handled = true;
                break;
            case Key.F5:
                await vm.RefreshAsync(n);
                e.Handled = true;
                break;
            case Key.F2 when n.Object != null && n.Target != null && n.Type == NodeType.Object:
                await Forms.DdlActions.RenameAsync(vm.Main, n, n.Target, n.Object);
                e.Handled = true;
                break;
            case Key.Delete when n.Object != null && n.Target != null && n.Type == NodeType.Object:
                await Forms.DdlActions.DropAsync(vm.Main, n, n.Target, n.Object);
                e.Handled = true;
                break;
            case Key.C when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                await Services.Dialogs.CopyTextAsync(n.Object?.IsRoutine == true ? n.Object.Signature : n.Object?.QualifiedName ?? n.Label);
                e.Handled = true;
                break;
        }
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is { } n) _ = Vm.RefreshAsync(n);
        else Vm?.LoadConnections();
    }

    // keyboard (menu key / Shift+F10), and pointer right-clicks on platforms that raise it
    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        bool byPointer = e.TryGetPosition(Tree, out _);
        if (OpenMenu(NodeOf(e.Source), atPointer: byPointer)) e.Handled = true;
    }

    private DateTime _lastMenu;

    /// <summary>The menu opened most recently (for tests).</summary>
    public ContextMenu? LastMenu { get; private set; }

    private bool OpenMenu(ExplorerNode? node, bool atPointer)
    {
        var vm = Vm;
        // one click raises both the release and ContextRequested: open once
        if (vm == null || (LastMenu is { IsOpen: true } && (DateTime.UtcNow - _lastMenu).TotalMilliseconds < 300)) return false;
        node ??= vm.Selected;
        if (node == null) return false;
        vm.Selected = node;
        var menu = MenuBuilder.Build(ExplorerActions.Build(node, vm.Main));
        if (menu.Items.Count == 0) return false;
        LastMenu?.Close();
        _lastMenu = DateTime.UtcNow;
        LastMenu = menu;
        // Anchored to the tree itself, which never goes away: the element under the pointer belongs to a recycled
        // row and may be detached by the time the menu opens, and a popup cannot open from a detached control.
        if (!atPointer && Tree.ContainerFromItem(node) is Control row)
        {
            menu.Placement = PlacementMode.BottomEdgeAlignedLeft;
            menu.PlacementTarget = row;
        }
        menu.Open(Tree);
        return true;
    }
}
