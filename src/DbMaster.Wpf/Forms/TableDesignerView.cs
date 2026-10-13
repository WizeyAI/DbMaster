using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using DbMaster.Wpf.Controls;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Forms;

/// <summary>View for <see cref="TableDesignerViewModel"/> (built in code: one grid, a few fields, a live SQL pane).</summary>
public sealed class TableDesignerView : UserControl
{
    private readonly DataGridView _grid = new() { ShowTypesInHeader = false };
    private readonly SqlEditor _sql = new() { IsReadOnly = true };
    private TableDesignerViewModel? _vm;

    public TableDesignerView()
    {
        this.Dyn(BackgroundProperty, "Bg1");
        var name = new TextBox { Width = 240 };
        name.SetBinding(TextBox.TextProperty, new Binding("TableName") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var schema = new ComboBox { MinWidth = 160 }
            .Bind(ItemsControl.ItemsSourceProperty, "Schemas")
            .Bind(System.Windows.Controls.Primitives.Selector.SelectedItemProperty, "Schema", mode: BindingMode.TwoWay);
        var comment = new TextBox { Width = 320 }.Hint("Table comment");
        comment.SetBinding(TextBox.TextProperty, new Binding("Comment") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var unlogged = new CheckBox { Content = "Unlogged" }
            .Bind(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, "Unlogged", mode: BindingMode.TwoWay)
            .Bind(VisibilityProperty, "IsNew", converter: Converters.Visible);

        Button Tool(IconKind icon, string text, Action a, string? tip = null)
        {
            var content = new Stack { Orientation = Orientation.Horizontal, Spacing = 5 };
            content.Children.Add(new AppIcon { Kind = icon, VerticalAlignment = VerticalAlignment.Center });
            if (text.Length > 0) content.Children.Add(UiKit.Text(text));
            var b = new Button { Content = content }.Styled("ToolButton").Tip(tip ?? text);
            b.Click += (_, _) => a();
            return b;
        }

        var top = new WrapPanel { Margin = new Thickness(10, 5, 10, 5), Orientation = Orientation.Horizontal };
        top.Children.Add(Labeled("Schema", schema));
        top.Children.Add(Labeled("Table name", name));
        top.Children.Add(Labeled("Comment", comment));
        top.Children.Add(new Border { Child = unlogged, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 4) });

        var toolbar = new Stack { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 8, 4) };
        toolbar.Children.Add(Tool(IconKind.TableColumnPlusAfter, "Add column", () =>
        {
            _vm?.AddColumnCommand.Execute(null);
            if (_grid.Source is { RowCount: > 0 } s) _grid.SelectCell(s.RowCount - 1, 0);
            _grid.FocusGrid();
        }));
        toolbar.Children.Add(Tool(IconKind.TableColumnRemove, "Remove", () => _vm?.RemoveColumns(_grid.SelectedRows().ToList())));
        toolbar.Children.Add(Tool(IconKind.ArrowUp, "", () => { if (_vm?.Move(_grid.CurrentRow, -1) == true) _grid.SelectCell(_grid.CurrentRow - 1, _grid.CurrentColumn); }, "Move up"));
        toolbar.Children.Add(Tool(IconKind.ArrowDown, "", () => { if (_vm?.Move(_grid.CurrentRow, 1) == true) _grid.SelectCell(_grid.CurrentRow + 1, _grid.CurrentColumn); }, "Move down"));
        var hint = UiKit.Text("Double-click or Space toggles checkboxes · Enter/F2 edits · type names like varchar(80), numeric(12,2), uuid, jsonb", "Faint", 11.5);
        hint.Margin = new Thickness(12, 0, 12, 0);
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        toolbar.Children.Add(hint);

        var checks = new TextBox
        {
            AcceptsReturn = true, Height = 56, TextWrapping = TextWrapping.NoWrap, VerticalContentAlignment = VerticalAlignment.Top,
            VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto,
        }.Hint("CHECK expressions, one per line (e.g. price >= 0)");
        checks.SetResourceReference(FontFamilyProperty, "MonoFont");
        checks.SetBinding(TextBox.TextProperty, new Binding("Checks") { UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        var error = UiKit.SelectableText(null).Dyn(ForegroundProperty, "Danger")
            .Bind(TextBox.TextProperty, "Error", mode: BindingMode.OneWay)
            .Bind(VisibilityProperty, "Error", converter: Converters.VisibleIfSet);
        error.Margin = new Thickness(12, 4, 12, 4);
        error.MaxHeight = 120;
        error.VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Auto;
        var apply = new Button { Content = "Apply", MinWidth = 80 }.Styled("PrimaryButton");
        apply.Click += (_, _) => _vm?.ApplyCommand.Execute(null);
        var open = new Button { Content = "Open in editor" };
        open.Click += (_, _) => _vm?.OpenSqlInEditorCommand.Execute(null);
        var bottomBar = new Stack { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 6, 12, 6), Spacing = 6 };
        bottomBar.Children.Add(open);
        bottomBar.Children.Add(apply);

        var sqlPane = new DockPanel();
        var sqlHeader = UiKit.Text("SQL", "Section");
        sqlHeader.Margin = new Thickness(12, 6, 0, 2);
        sqlPane.Children.Add(sqlHeader.Docked(Dock.Top));
        sqlPane.Children.Add(bottomBar.Docked(Dock.Bottom));
        sqlPane.Children.Add(error.Docked(Dock.Bottom));
        var sqlFrame = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Child = _sql };
        sqlFrame.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        sqlPane.Children.Add(sqlFrame);

        // the grid and its check constraints take the flexible row; the splitter resizes the SQL pane (fixed row) against them
        var upper = new DockPanel();
        var checksBox = new StackPanel { Margin = new Thickness(12, 6, 12, 6) };
        var checksHeader = UiKit.Text("Check constraints", "Section");
        checksHeader.Margin = new Thickness(0, 0, 0, 4);
        checksBox.Children.Add(checksHeader);
        checksBox.Children.Add(checks);
        upper.Children.Add(checksBox.Docked(Dock.Bottom));
        upper.Children.Add(_grid);
        var mid = new Grid().Rows("*,Auto,240");
        mid.RowDefinitions[0].MinHeight = 160;
        mid.RowDefinitions[2].MinHeight = 100;
        mid.Children.Add(upper);
        var split = new GridSplitter { ResizeDirection = GridResizeDirection.Rows, ResizeBehavior = GridResizeBehavior.PreviousAndNext, Height = 6, HorizontalAlignment = HorizontalAlignment.Stretch };
        mid.Children.Add(split.At(1));
        mid.Children.Add(sqlPane.At(2));

        var root = new DockPanel();
        root.Children.Add(top.Docked(Dock.Top));
        root.Children.Add(toolbar.Docked(Dock.Top));
        root.Children.Add(mid);
        Content = root;

        _grid.CellDoubleClicked += (_, e) =>
        {
            if (e.Column is 2 or 4 or 5 or 6) (_grid.Source as DesignerGridSource)?.Toggle(e.Row, e.Column);
            else _grid.BeginEdit();
        };
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Space && _grid.CurrentRow >= 0 && _grid.CurrentColumn is 2 or 4 or 5 or 6 && !_grid.IsEditing)
            {
                (_grid.Source as DesignerGridSource)?.Toggle(_grid.CurrentRow, _grid.CurrentColumn);
                e.Handled = true;
            }
            else if (e.Key == Key.Delete && !_grid.IsEditing) { _vm?.RemoveColumns(_grid.SelectedRows().ToList()); e.Handled = true; }
        };

        DataContextChanged += (_, _) => Attach(DataContext as TableDesignerViewModel);
        // a closed tab must not stay subscribed to its view model
        Unloaded += (_, _) => { if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged; };
        Loaded += (_, _) => { if (_vm != null) { _vm.PropertyChanged -= OnVmPropertyChanged; _vm.PropertyChanged += OnVmPropertyChanged; _sql.Text = _vm.Sql; } };
    }

    private static FrameworkElement Labeled(string label, FrameworkElement input)
    {
        var p = new Stack { Margin = new Thickness(0, 0, 14, 0), Spacing = 3 };
        p.Children.Add(UiKit.Text(label, "Dim", 12));
        p.Children.Add(input);
        return p;
    }

    private void Attach(TableDesignerViewModel? vm)
    {
        if (_vm != null) _vm.PropertyChanged -= OnVmPropertyChanged;
        _vm = vm;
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
