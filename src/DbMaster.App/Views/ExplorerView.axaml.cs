using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class ExplorerView : UserControl
{
    public ExplorerView() => InitializeComponent();

    private ExplorerViewModel? Vm => DataContext as ExplorerViewModel;

    private void OnChevronPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Control { DataContext: ExplorerNode n } && Vm != null)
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

    private void OnContextRequested(object? sender, ContextRequestedEventArgs e)
    {
        var vm = Vm;
        if (vm == null) return;
        var source = e.Source as Control;
        var node = source?.DataContext as ExplorerNode ?? vm.Selected;
        if (node == null) return;
        vm.Selected = node;
        var menu = MenuBuilder.Build(ExplorerActions.Build(node, vm.Main));
        if (menu.Items.Count == 0) return;
        menu.Open(source ?? Tree);
        e.Handled = true;
    }
}
