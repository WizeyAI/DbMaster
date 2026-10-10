using Avalonia.Controls;
using Avalonia.Input;
using DbMaster.App.ViewModels;

namespace DbMaster.App.Views;

public partial class HistoryDocumentView : UserControl
{
    public HistoryDocumentView() => InitializeComponent();
    private void OnDoubleTapped(object? sender, TappedEventArgs e) => (DataContext as HistoryDocumentViewModel)?.OpenCommand.Execute(null);
}
