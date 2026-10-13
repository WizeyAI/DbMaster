using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView()
    {
        InitializeComponent();
        // Right-click: remember the row under the press (the list item selects it), then open the menu on release.
        // Both handlers see handled events too, so nothing in a row's template can swallow the menu.
        Tree.AddHandler(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler((_, e) => _rightPressed = NodeOf(e.OriginalSource)), handledEventsToo: true);
        Tree.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler((_, e) =>
        {
            var node = _rightPressed ?? NodeOf(e.OriginalSource);
            _rightPressed = null;
            if (OpenMenu(node, atPointer: true)) e.Handled = true;
        }), handledEventsToo: true);
    }

    private ExplorerNode? _rightPressed;
    private ExplorerViewModel? Vm => DataContext as ExplorerViewModel;

    /// <summary>The tree row an input event came from (any element inside a row carries the row's node).</summary>
    private static ExplorerNode? NodeOf(object? source)
    {
        for (var d = source as DependencyObject; d != null; d = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
        {
            if (d is ListBoxItem { DataContext: ExplorerNode n }) return n;
            if (d is ListBox) return null;
        }
        return null;
    }

    private void OnChevronPressed(object sender, MouseButtonEventArgs e)
    {
        // only the left button expands; a right-click on the arrow opens the row's menu like anywhere else
        if (sender is FrameworkElement { DataContext: ExplorerNode n } && Vm != null)
        {
            _ = Vm.ToggleAsync(n);
            e.Handled = true;
        }
    }

    private async void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || NodeOf(e.OriginalSource) is not { } n || Vm == null) return;
        e.Handled = true;
        await ExplorerActions.DefaultAsync(n, Vm.Main);
    }

    private async void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        var vm = Vm;
        if (vm?.Selected is not { } n) return;
        bool ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        switch (key)
        {
            case Key.Apps:
            case Key.F10 when shift:
                e.Handled = OpenMenu(n, atPointer: false);
                break;
            case Key.Enter:
                e.Handled = true;
                await ExplorerActions.DefaultAsync(n, vm.Main);
                break;
            case Key.Right when !n.IsExpanded && n.CanExpand:
                e.Handled = true;
                await vm.ExpandAsync(n);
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
                e.Handled = true;
                await vm.RefreshAsync(n);
                break;
            case Key.F2 when n.Object != null && n.Target != null && n.Type == NodeType.Object:
                e.Handled = true;
                await Forms.DdlActions.RenameAsync(vm.Main, n, n.Target, n.Object);
                break;
            case Key.Delete when n.Object != null && n.Target != null && n.Type == NodeType.Object:
                e.Handled = true;
                await Forms.DdlActions.DropAsync(vm.Main, n, n.Target, n.Object);
                break;
            case Key.C when ctrl:
                e.Handled = true;
                await Services.Dialogs.CopyTextAsync(n.Object?.IsRoutine == true ? n.Object.Signature : n.Object?.QualifiedName ?? n.Label);
                break;
        }
    }

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        if (Vm?.Selected is { } n) _ = Vm.RefreshAsync(n);
        else Vm?.LoadConnections();
    }

    /// <summary>The menu opened most recently (for tests).</summary>
    public ContextMenu? LastMenu { get; private set; }

    private bool OpenMenu(ExplorerNode? node, bool atPointer)
    {
        var vm = Vm;
        if (vm == null) return false;
        node ??= vm.Selected;
        if (node == null) return false;
        vm.Selected = node;
        var menu = MenuBuilder.Build(ExplorerActions.Build(node, vm.Main));
        if (menu.Items.Count == 0) return false;
        if (LastMenu != null) LastMenu.IsOpen = false;
        LastMenu = menu;
        // Anchored to the tree, which never goes away (a row's elements are recycled when the list scrolls).
        menu.PlacementTarget = Tree;
        if (!atPointer && Tree.ItemContainerGenerator.ContainerFromItem(node) is FrameworkElement row)
        {
            menu.PlacementTarget = row;
            menu.Placement = PlacementMode.Bottom;
        }
        else menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        return true;
    }
}
