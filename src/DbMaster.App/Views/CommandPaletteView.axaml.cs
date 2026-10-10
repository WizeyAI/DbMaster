using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class CommandPaletteView : UserControl
{
    public CommandPaletteView()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && IsVisible)
                Dispatcher.UIThread.Post(() => { Input.Focus(); Input.CaretIndex = Input.Text?.Length ?? 0; }, DispatcherPriority.Input);
        };
    }

    private CommandPaletteViewModel? Vm => DataContext as CommandPaletteViewModel;

    private void OnInputKeyDown(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Vm?.Move(1); List.ScrollIntoView(Vm?.Selected!); e.Handled = true; break;
            case Key.Up: Vm?.Move(-1); List.ScrollIntoView(Vm?.Selected!); e.Handled = true; break;
            case Key.PageDown: Vm?.Move(8); e.Handled = true; break;
            case Key.PageUp: Vm?.Move(-8); e.Handled = true; break;
            case Key.Enter: _ = Vm?.ExecuteAsync(null); e.Handled = true; break;
            case Key.Escape: Vm?.Close(); e.Handled = true; break;
        }
    }

    private void OnItemTapped(object? sender, TappedEventArgs e)
    {
        if ((e.Source as Control)?.DataContext is PaletteItem item) _ = Vm?.ExecuteAsync(item);
    }

    private void OnBackdropPressed(object? sender, PointerPressedEventArgs e) => Vm?.Close();
    private void OnCardPressed(object? sender, PointerPressedEventArgs e) => e.Handled = true;
}
