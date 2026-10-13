using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Forms;

public sealed partial class TasksDocumentViewModel : DocumentViewModel
{
    public System.Collections.ObjectModel.ObservableCollection<BackgroundTask> Tasks => TaskCenter.Tasks;
    [ObservableProperty] private BackgroundTask? _selected;

    public TasksDocumentViewModel()
    {
        _onChanged = () => { if (Selected == null) Selected = TaskCenter.Tasks.FirstOrDefault(); };
        Title = "Tasks";
        Icon = IconKind.ProgressClock;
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
        this.Dyn(BackgroundProperty, "Bg1");
        var list = new ListBox
        {
            ItemTemplate = new DataTemplate(typeof(BackgroundTask)) { VisualTree = new FrameworkElementFactory(typeof(TaskRow)) },
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Styled("FlatList")
            .Bind(ItemsControl.ItemsSourceProperty, "Tasks")
            .Bind(Selector.SelectedItemProperty, "Selected", mode: BindingMode.TwoWay);
        var log = new ListBox { FontSize = 12 }.Styled("FlatList").Bind(ItemsControl.ItemsSourceProperty, "Selected.Log");
        log.SetResourceReference(FontFamilyProperty, "MonoFont");
        var clear = new Button { Content = "Clear finished", HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 4, 6, 2) }
            .Styled("ToolButton").Bind(ButtonBase.CommandProperty, "ClearFinishedCommand");
        var left = new DockPanel();
        left.Children.Add(clear.Docked(Dock.Top));
        left.Children.Add(list);
        var empty = UiKit.Text("No background tasks yet. Exports, imports, backups and restores appear here.", "Faint")
            .Bind(VisibilityProperty, "Tasks.Count", converter: Converters.VisibleIfZero);
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        empty.IsHitTestVisible = false;
        var grid = new Grid().Cols("380,Auto,*");
        grid.ColumnDefinitions[0].MinWidth = 200;
        grid.Children.Add(left);
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Width = 6 };
        grid.Children.Add(split.At(0, 1));
        var logBox = new DockPanel();
        var logHeader = UiKit.Text("LOG", "Section");
        logHeader.Margin = new Thickness(12, 8, 0, 4);
        logBox.Children.Add(logHeader.Docked(Dock.Top));
        log.Margin = new Thickness(8, 0, 0, 0);
        logBox.Children.Add(log);
        grid.Children.Add(logBox.At(0, 2));
        var root = new Grid();
        root.Children.Add(grid);
        root.Children.Add(empty);
        Content = root;
    }

    /// <summary>One task in the list (its DataContext is the <see cref="BackgroundTask"/>).</summary>
    public sealed class TaskRow : Grid
    {
        public TaskRow()
        {
            this.Cols("*,Auto");
            Margin = new Thickness(6, 4, 6, 4);
            var title = UiKit.Text(null).Bind(TextBlock.TextProperty, "Title");
            title.FontWeight = FontWeights.SemiBold;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var status = UiKit.Text(null, "Dim", 12).Bind(TextBlock.TextProperty, "Status");
            status.TextTrimming = TextTrimming.CharacterEllipsis;
            var bar = new ProgressBar { Height = 4, MinHeight = 4, Minimum = 0, Maximum = 100, Margin = new Thickness(0, 4, 0, 2) }
                .Bind(RangeBase.ValueProperty, "ProgressPercent", mode: BindingMode.OneWay)
                .Bind(ProgressBar.IsIndeterminateProperty, "IsIndeterminate", mode: BindingMode.OneWay)
                .Bind(VisibilityProperty, "IsRunning", converter: Converters.Visible);
            var state = UiKit.Text(null, "Faint", 11.5);
            var mb = new MultiBinding { StringFormat = "{0} · {1}", Mode = BindingMode.OneWay };
            mb.Bindings.Add(new Binding("StateText"));
            mb.Bindings.Add(new Binding("Elapsed"));
            state.SetBinding(TextBlock.TextProperty, mb);

            var cancel = new Button { Content = new AppIcon { Kind = IconKind.StopCircleOutline }.Dyn(AppIcon.ForegroundProperty, "Danger") }
                .Styled("ToolButton").Tip("Cancel")
                .Bind(ButtonBase.CommandProperty, "CancelCommand")
                .Bind(VisibilityProperty, "IsRunning", converter: Converters.Visible);
            var open = new Button { Content = new AppIcon { Kind = IconKind.FolderOpen } }
                .Styled("ToolButton").Tip("Open folder")
                .Bind(ButtonBase.CommandProperty, "OpenCommand")
                .Bind(VisibilityProperty, "HasResult", converter: Converters.Visible);
            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
            right.Children.Add(cancel);
            right.Children.Add(open);

            var text = new Stack { Spacing = 1 };
            text.Children.Add(title);
            text.Children.Add(status);
            text.Children.Add(bar);
            text.Children.Add(state);
            Children.Add(text);
            Children.Add(right.At(0, 1));
        }
    }
}
