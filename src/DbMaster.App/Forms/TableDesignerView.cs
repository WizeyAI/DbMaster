using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using DbMaster.App.Controls;
using DbMaster.App.Controls.Data;
using Material.Icons;
using Material.Icons.Avalonia;

namespace DbMaster.App.Forms;

/// <summary>View for <see cref="TableDesignerViewModel"/> (built in code: one grid, a few fields, a live SQL pane).</summary>
public sealed class TableDesignerView : UserControl
{
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly SqlEditor _sql = new() { IsReadOnly = true };
    private TableDesignerViewModel? _vm;

    public TableDesignerView()
    {
        Background = (IBrush?)Application.Current!.FindResource("Bg1");
        var name = new TextBox { Width = 240, [!TextBox.TextProperty] = new Binding("TableName") };
        var schema = new ComboBox { MinWidth = 160, [!ItemsControl.ItemsSourceProperty] = new Binding("Schemas"), [!SelectingItemsControl.SelectedItemProperty] = new Binding("Schema") };
        var comment = new TextBox { Width = 320, PlaceholderText = "Table comment", [!TextBox.TextProperty] = new Binding("Comment") };
        var unlogged = new CheckBox { Content = "Unlogged", [!CheckBox.IsCheckedProperty] = new Binding("Unlogged"), [!IsVisibleProperty] = new Binding("IsNew") };

        Button Tool(MaterialIconKind icon, string text, Action a, string? tip = null)
        {
            var b = new Button { Classes = { "tool" }, Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { new MaterialIcon { Kind = icon }, new TextBlock { Text = text } } } };
            ToolTip.SetTip(b, tip ?? text);
            b.Click += (_, _) => a();
            return b;
        }

        var top = new WrapPanel { Margin = new Thickness(12, 8), Orientation = Orientation.Horizontal };
        top.Children.Add(Labeled("Schema", schema));
        top.Children.Add(Labeled("Table name", name));
        top.Children.Add(Labeled("Comment", comment));
        top.Children.Add(new Border { Child = unlogged, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 4) });

        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 8, 4) };
        toolbar.Children.Add(Tool(MaterialIconKind.TableColumnPlusAfter, "Add column", () => { _vm?.AddColumnCommand.Execute(null); _grid.SelectCell(_grid.Source!.RowCount - 1, 0); _grid.FocusGrid(); }));
        toolbar.Children.Add(Tool(MaterialIconKind.TableColumnRemove, "Remove", () => _vm?.RemoveColumns(_grid.SelectedRows().ToList())));
        toolbar.Children.Add(Tool(MaterialIconKind.ArrowUp, "", () => { _vm?.Move(_grid.CurrentRow, -1); _grid.SelectCell(Math.Max(0, _grid.CurrentRow - 1), _grid.CurrentColumn); }, "Move up"));
        toolbar.Children.Add(Tool(MaterialIconKind.ArrowDown, "", () => { _vm?.Move(_grid.CurrentRow, 1); _grid.SelectCell(_grid.CurrentRow + 1, _grid.CurrentColumn); }, "Move down"));
        toolbar.Children.Add(new TextBlock { Text = "Double-click or Space toggles checkboxes · Enter/F2 edits · type names like varchar(80), numeric(12,2), uuid, jsonb", Classes = { "faint" }, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0) });

        var checks = new TextBox { AcceptsReturn = true, Height = 56, PlaceholderText = "CHECK expressions, one per line (e.g. price >= 0)", Classes = { "mono" }, [!TextBox.TextProperty] = new Binding("Checks") };
        var error = new SelectableTextBlock { Foreground = Services.Icons.Brush("#F26B6B"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12, 4), [!TextBlock.TextProperty] = new Binding("Error"), [!IsVisibleProperty] = new Binding("Error") { Converter = Avalonia.Data.Converters.ObjectConverters.IsNotNull } };
        var apply = new Button { Classes = { "primary" }, Content = "Apply", Margin = new Thickness(4, 0) };
        apply.Click += (_, _) => _vm?.ApplyCommand.Execute(null);
        var open = new Button { Content = "Open in editor" };
        open.Click += (_, _) => _vm?.OpenSqlInEditorCommand.Execute(null);
        var bottomBar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 6), Spacing = 6, Children = { open, apply } };

        var sqlPane = new DockPanel();
        var sqlHeader = new TextBlock { Text = "SQL", Classes = { "section" }, Margin = new Thickness(12, 6, 0, 2) };
        DockPanel.SetDock(sqlHeader, Dock.Top);
        DockPanel.SetDock(bottomBar, Dock.Bottom);
        DockPanel.SetDock(error, Dock.Bottom);
        sqlPane.Children.Add(sqlHeader);
        sqlPane.Children.Add(bottomBar);
        sqlPane.Children.Add(error);
        sqlPane.Children.Add(new Border { BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = (IBrush?)Application.Current!.FindResource("BorderBrush"), Child = _sql });

        var mid = new Grid { RowDefinitions = new RowDefinitions("*,Auto,Auto,240") };
        mid.Children.Add(_grid);
        var checksBox = new StackPanel { Margin = new Thickness(12, 6), Children = { new TextBlock { Text = "Check constraints", Classes = { "section" }, Margin = new Thickness(0, 0, 0, 4) }, checks } };
        Grid.SetRow(checksBox, 1);
        mid.Children.Add(checksBox);
        var split = new GridSplitter { Height = 1, ResizeDirection = GridResizeDirection.Rows };
        Grid.SetRow(split, 2);
        mid.Children.Add(split);
        Grid.SetRow(sqlPane, 3);
        mid.Children.Add(sqlPane);

        var root = new DockPanel();
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(top);
        root.Children.Add(toolbar);
        root.Children.Add(mid);
        Content = root;

        _grid.CellDoubleClicked += (_, e) =>
        {
            if (e.Column is 2 or 4 or 5 or 6) (_grid.Source as DesignerGridSource)?.Toggle(e.Row, e.Column);
            else _grid.BeginEdit();
        };
        _grid.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key == Key.Space && _grid.CurrentColumn is 2 or 4 or 5 or 6 && !_grid.IsEditing)
            {
                (_grid.Source as DesignerGridSource)?.Toggle(_grid.CurrentRow, _grid.CurrentColumn);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && !_grid.IsEditing) { _vm?.RemoveColumns(_grid.SelectedRows().ToList()); e.Handled = true; }
        }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    private static Control Labeled(string label, Control input) => new StackPanel
    {
        Margin = new Thickness(0, 0, 14, 0), Spacing = 3,
        Children = { new TextBlock { Text = label, Classes = { "dim" }, FontSize = 12 }, input },
    };

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = DataContext as TableDesignerViewModel;
        if (_vm == null) return;
        _grid.Source = _vm.Columns;
        _sql.Text = _vm.Sql;
        _vm.PropertyChanged += OnVmPropertyChanged;
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs p)
    {
        if (p.PropertyName == nameof(TableDesignerViewModel.Sql) && sender is TableDesignerViewModel vm && vm == _vm) _sql.Text = vm.Sql;
    }
}
