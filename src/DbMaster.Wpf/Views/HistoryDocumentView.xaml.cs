using System.Windows.Controls;
using System.Windows.Input;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Views;

public partial class HistoryDocumentView : UserControl
{
    public HistoryDocumentView() => InitializeComponent();

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) (DataContext as HistoryDocumentViewModel)?.OpenCommand.Execute(null);
    }
}
