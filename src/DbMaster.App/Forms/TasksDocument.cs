using DbMaster.App.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Forms;

public sealed partial class TasksDocumentViewModel : DocumentViewModel
{
    public System.Collections.ObjectModel.ObservableCollection<BackgroundTask> Tasks => TaskCenter.Tasks;
    [ObservableProperty] private BackgroundTask? _selected;

    public TasksDocumentViewModel()
    {
        _onChanged = () => { if (Selected == null) Selected = TaskCenter.Tasks.FirstOrDefault(); };
        Title = "Tasks";
        Icon = MaterialIconKind.ProgressClock;
        _selected = TaskCenter.Tasks.FirstOrDefault();
        TaskCenter.Changed += _onChanged;
    }

    private readonly Action _onChanged;

    public override Task OnClosedAsync()
    {
        TaskCenter.Changed -= _onChanged; // a static event would keep every closed Tasks tab alive
        return Task.CompletedTask;
    }

    [RelayCommand] private void ClearFinished() => TaskCenter.ClearFinished();
}

public sealed class TasksDocumentView : UserControl
{
    public TasksDocumentView()
    {
        Background = (IBrush?)Application.Current!.FindResource("Bg1");
        var list = new ListBox { Classes = { "flat" }, [!ItemsControl.ItemsSourceProperty] = new Binding("Tasks"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Selected") };
        list.ItemTemplate = new FuncDataTemplate<BackgroundTask>((t, _) =>
        {
            var title = new TextBlock { FontWeight = FontWeight.SemiBold, [!TextBlock.TextProperty] = new Binding("Title"), TextTrimming = TextTrimming.CharacterEllipsis };
            var status = new TextBlock { Classes = { "dim" }, FontSize = 12, [!TextBlock.TextProperty] = new Binding("Status"), TextTrimming = TextTrimming.CharacterEllipsis };
            var bar = new ProgressBar { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 4, 0, 0),
                [!ProgressBar.ValueProperty] = new Binding("ProgressPercent"), [!ProgressBar.IsIndeterminateProperty] = new Binding("IsIndeterminate"), [!IsVisibleProperty] = new Binding("IsRunning") };
            var state = new TextBlock { FontSize = 11.5, Classes = { "faint" }, [!TextBlock.TextProperty] = new MultiBinding { StringFormat = "{0} · {1}", Bindings = { new Binding("StateText"), new Binding("Elapsed") } } };
            var cancel = new Button { Classes = { "tool" }, Content = new AppIcon { Kind = MaterialIconKind.StopCircleOutline, Foreground = Icons.Brush("#F26B6B") }, [!Button.CommandProperty] = new Binding("CancelCommand"), [!IsVisibleProperty] = new Binding("IsRunning") };
            ToolTip.SetTip(cancel, "Cancel");
            var open = new Button { Classes = { "tool" }, Content = new AppIcon { Kind = MaterialIconKind.FolderOpen }, [!Button.CommandProperty] = new Binding("OpenCommand"), [!IsVisibleProperty] = new Binding("HasResult") };
            ToolTip.SetTip(open, "Open folder");
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Children = { cancel, open } };
            var g = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(10, 5) };
            g.Children.Add(new StackPanel { Spacing = 1, Children = { title, status, bar, state } });
            Grid.SetColumn(right, 1);
            g.Children.Add(right);
            return g;
        });
        var log = new ListBox { Classes = { "flat" }, FontFamily = (FontFamily)Application.Current!.FindResource("MonoFont")!, FontSize = 12, [!ItemsControl.ItemsSourceProperty] = new Binding("Selected.Log") };
        var clear = new Button { Classes = { "tool" }, Content = "Clear finished", [!Button.CommandProperty] = new Binding("ClearFinishedCommand"), HorizontalAlignment = HorizontalAlignment.Right };
        var left = new DockPanel { Children = { clear, list } };
        DockPanel.SetDock(clear, Dock.Top);
        var empty = new TextBlock { Text = "No background tasks yet. Exports, imports, backups and restores appear here.", Classes = { "faint" }, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            [!IsVisibleProperty] = new Binding("!Tasks.Count") };
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("380,Auto,*") };
        grid.Children.Add(left);
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Columns };
        Grid.SetColumn(split, 1);
        grid.Children.Add(split);
        var logBox = new DockPanel();
        var logHeader = new TextBlock { Text = "LOG", Classes = { "section" }, Margin = new Thickness(12, 8, 0, 4) };
        DockPanel.SetDock(logHeader, Dock.Top);
        logBox.Children.Add(logHeader);
        logBox.Children.Add(log);
        Grid.SetColumn(logBox, 2);
        grid.Children.Add(logBox);
        Content = new Panel { Children = { grid, empty } };
    }
}
