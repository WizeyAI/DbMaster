using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

public partial class CommandPaletteView : UserControl
{
    public CommandPaletteView()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible)
                Dispatcher.BeginInvoke(() => { Input.Focus(); Keyboard.Focus(Input); Input.CaretIndex = Input.Text?.Length ?? 0; }, DispatcherPriority.Input);
        };
    }

    private CommandPaletteViewModel? Vm => DataContext as CommandPaletteViewModel;

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down: Vm?.Move(1); Reveal(); e.Handled = true; break;
            case Key.Up: Vm?.Move(-1); Reveal(); e.Handled = true; break;
            case Key.PageDown: Vm?.Move(8); Reveal(); e.Handled = true; break;
            case Key.PageUp: Vm?.Move(-8); Reveal(); e.Handled = true; break;
            case Key.Enter: _ = Vm?.ExecuteAsync(null); e.Handled = true; break;
            case Key.Escape: Vm?.Close(); e.Handled = true; break;
        }
    }

    private void Reveal()
    {
        if (Vm?.Selected is { } s) List.ScrollIntoView(s);
    }

    private void OnItemClicked(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is PaletteItem item) _ = Vm?.ExecuteAsync(item);
    }

    private void OnBackdropPressed(object sender, MouseButtonEventArgs e) => Vm?.Close();
    private void OnCardPressed(object sender, MouseButtonEventArgs e) => e.Handled = true;
}
