using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DbMaster.App.Controls.Data;
using DbMaster.App.ViewModels;
using DbMaster.Core.Completion;

namespace DbMaster.App.Views;

public partial class QueryDocumentView : UserControl, IQueryEditorHost
{
    private QueryDocumentViewModel? _vm;
    private bool _loadingText;

    public QueryDocumentView()
    {
        InitializeComponent();
        Editor.RunStatementRequested += (_, _) => _ = _vm?.RunAsync(false);
        Editor.RunAllRequested += (_, _) => _ = _vm?.RunAsync(true);
        Editor.CancelRequested += (_, _) => _vm?.CancelCommand.Execute(null);
        Editor.ExplainRequested += (_, _) => _vm?.ExplainCommand.Execute("plan");
        Editor.SaveRequested += (_, _) => _vm?.SaveCommand.Execute(null);
        Editor.TextChanged += (_, _) => { if (!_loadingText && _vm != null) _vm.IsDirty = _vm.FilePath != null || _vm.IsDirty; };
        Editor.CaretMoved += (_, _) => { var (l, c) = Editor.CaretPosition; CaretText.Text = $"Ln {l}, Col {c}"; };
        Editor.SchemaProvider = () => _vm?.Schema;
        Editor.SchemaLoader = () => _vm?.LoadSchemaAsync() ?? Task.FromResult<SchemaCache?>(null);
        Grid.HeaderClicked += (_, e) => { if (_vm?.SelectedResult is { IsEditing: false } r) r.HeaderClicked(e.Column); };
        Grid.CellDoubleClicked += async (_, e) =>
        {
            if (_vm?.SelectedResult is { IsEditing: true } && Grid.Source is { } src && !src.Columns[e.Column].IsReadOnly)
            {
                var v = src.GetCell(e.Row, e.Column);
                if (v == null || (v.Length < 200 && !v.Contains('\n') && !src.Columns[e.Column].IsJson)) Grid.BeginEdit();
                else { var (changed, nv) = await CellViewer.Show(src.Columns[e.Column], v, true); if (changed) src.SetCell(e.Row, e.Column, nv); }
                return;
            }
            ShowCell(e.Row, e.Column);
        };
        Grid.DeleteRequested += (_, _) => (Grid.Source as EditableGridSource)?.DeleteRows(Grid.SelectedRows().ToList());
        Grid.InsertRequested += (_, _) => { if (Grid.Source is EditableGridSource es) { var at = es.AddRow(Grid.CurrentRow + 1); Grid.SelectCell(at, 0); } };
        Grid.ContextMenuBuilding += (_, e) =>
        {
            if (e.Row < 0 || e.Column < 0) return;
            var view = new MenuItem { Header = "View value…".Replace("_", "__") };
            view.Click += (_, _) => ShowCell(e.Row, e.Column);
            e.Menu.Items.Insert(0, view);
            e.Menu.Items.Insert(1, new Separator());
        };
        Split.RowDefinitions[0].Height = new GridLength(1 - Services.AppServices.Settings.EditorSplit, GridUnitType.Star);
        Split.RowDefinitions[2].Height = new GridLength(Services.AppServices.Settings.EditorSplit, GridUnitType.Star);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        // DataContext goes to null when the tab closes; unsubscribe so the closed tab cannot call back into this view
        if (_vm != null) { _vm.Host = null; _vm.PropertyChanged -= OnVmPropertyChanged; }
        _vm = DataContext as QueryDocumentViewModel;
        if (_vm == null) return;
        _vm.Host = this;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _loadingText = true;
        Editor.Text = _vm.InitialText;
        Editor.CaretOffset = _vm.InitialCaret;
        _loadingText = false;
        Dispatcher.UIThread.Post(Editor.FocusEditor, DispatcherPriority.Input);
    }

    private void OnVmPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs p)
    {
        if (p.PropertyName == nameof(QueryDocumentViewModel.IsActive) && sender is QueryDocumentViewModel vm && vm == _vm && vm.IsActive)
            Dispatcher.UIThread.Post(Editor.FocusEditor, DispatcherPriority.Input);
    }

    private void ShowCell(int row, int col)
    {
        var src = Grid.Source;
        if (src == null || row < 0 || col < 0) return;
        _ = CellViewer.Show(src.Columns[col], src.GetCell(row, col), editable: false);
    }

    private void OnFormatClick(object? sender, RoutedEventArgs e) => Editor.FormatSql();
    private void OnCommentClick(object? sender, RoutedEventArgs e) => Editor.ToggleComment();

    // IQueryEditorHost
    public string Text { get => Editor.Text; set => Editor.Text = value; }
    public (string text, int offset) GetExecutableText(bool all) => Editor.GetExecutableText(all);
    public void MarkError(int offset) => Editor.MarkError(offset);
    public void ClearMarkers() => Editor.ClearMarkers();
    public void Flash(int offset, int length) => Editor.FlashStatement(offset, length);
    public void Insert(string text) => Editor.InsertAtCaret(text);
    public void FocusEditor() => Editor.FocusEditor();
    public int Caret => Editor.CaretOffset;
    public void EditorCommand(string name) => Editor.Command(name);
}
