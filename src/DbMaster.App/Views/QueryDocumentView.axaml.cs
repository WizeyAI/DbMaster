using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DbMaster.App.Controls.Data;
using DbMaster.App.ViewModels;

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
        Grid.HeaderClicked += (_, e) => _vm?.SelectedResult?.HeaderClicked(e.Column);
        Grid.CellDoubleClicked += (_, e) => ShowCell(e.Row, e.Column);
        Grid.ContextMenuBuilding += (_, e) =>
        {
            if (e.Row < 0 || e.Column < 0) return;
            var view = new MenuItem { Header = "View value…" };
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
        if (_vm != null) _vm.Host = null;
        _vm = DataContext as QueryDocumentViewModel;
        if (_vm == null) return;
        _vm.Host = this;
        _loadingText = true;
        Editor.Text = _vm.InitialText;
        Editor.CaretOffset = _vm.InitialCaret;
        _loadingText = false;
        _vm.PropertyChanged += (_, p) =>
        {
            if (p.PropertyName == nameof(QueryDocumentViewModel.IsActive) && _vm.IsActive)
                Dispatcher.UIThread.Post(Editor.FocusEditor, DispatcherPriority.Input);
        };
        Dispatcher.UIThread.Post(Editor.FocusEditor, DispatcherPriority.Input);
    }

    private void ShowCell(int row, int col)
    {
        var src = Grid.Source;
        if (src == null || row < 0 || col < 0) return;
        CellViewer.Show(src.Columns[col], src.GetCell(row, col), editable: false);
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
}
