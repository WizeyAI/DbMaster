using System.Collections.ObjectModel;
using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DbMaster.App.ViewModels;

/// <summary>
/// Split editor: documents live in one of two panes, each with its own tab strip and selected tab.
/// ActiveDocument is the focused tab; IsShown marks the selected tab of each pane.
/// </summary>
public sealed partial class MainViewModel
{
    private readonly DocumentViewModel?[] _current = new DocumentViewModel?[2];

    /// <summary>Tabs of the first and second pane, in document order.</summary>
    public ObservableCollection<DocumentViewModel> PrimaryDocuments { get; } = new();
    public ObservableCollection<DocumentViewModel> SecondaryDocuments { get; } = new();

    [ObservableProperty] private bool _isSplit;
    /// <summary>False = panes side by side, true = stacked.</summary>
    [ObservableProperty] private bool _splitDown;
    [ObservableProperty] private int _focusedPane;
    /// <summary>Share of the editor area given to the first pane.</summary>
    [ObservableProperty] private double _splitRatio = 0.5;

    public DocumentViewModel? CurrentIn(int pane) => _current[pane];
    public List<DocumentViewModel> DocumentsIn(int pane) => Documents.Where(d => (IsSplit ? d.Pane : 0) == pane).ToList();
    public bool HasSecondaryDocuments => SecondaryDocuments.Count > 0;

    private static T Also<T>(T t, Action<T> a) { a(t); return t; }

    private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null) foreach (DocumentViewModel d in e.NewItems) d.PropertyChanged += OnDocumentPaneChanged;
        if (e.OldItems != null) foreach (DocumentViewModel d in e.OldItems) d.PropertyChanged -= OnDocumentPaneChanged;
        OnPropertyChanged(nameof(HasDocuments));
        SyncPanes();
    }

    private void OnDocumentPaneChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Pane)) SyncPanes();
    }

    partial void OnIsSplitChanged(bool value) { SyncPanes(); UpdateShown(); }

    /// <summary>Brings both tab lists in line with Documents, moving as few items as possible.</summary>
    private void SyncPanes()
    {
        Sync(PrimaryDocuments, DocumentsIn(0));
        Sync(SecondaryDocuments, IsSplit ? DocumentsIn(1) : new List<DocumentViewModel>());
        OnPropertyChanged(nameof(HasSecondaryDocuments));
        PanesChanged?.Invoke();
    }

    private static void Sync(ObservableCollection<DocumentViewModel> target, List<DocumentViewModel> desired)
    {
        for (int i = target.Count - 1; i >= 0; i--) if (!desired.Contains(target[i])) target.RemoveAt(i);
        for (int i = 0; i < desired.Count; i++)
        {
            var at = target.IndexOf(desired[i]);
            if (at < 0) target.Insert(i, desired[i]);
            else if (at != i) target.Move(at, i);
        }
    }

    /// <summary>Raised after documents change pane or the split changes (the window re-hosts views).</summary>
    public event Action? PanesChanged;

    private void UpdateShown()
    {
        foreach (var d in Documents)
        {
            var pane = IsSplit ? d.Pane : 0;
            d.IsShown = _current[pane] == d || (_current[pane] == null && pane == 0 && d == ActiveDocument);
        }
    }

    /// <summary>Focuses the selected tab of a pane (clicking into a pane does this).</summary>
    public void FocusPane(int pane)
    {
        if (!IsSplit) pane = 0;
        if (_current[pane] is { } d && d != ActiveDocument) ActiveDocument = d;
        FocusedPane = pane;
    }

    [RelayCommand]
    private void FocusOtherPane()
    {
        if (IsSplit) FocusPane(1 - FocusedPane);
    }

    [RelayCommand]
    private void SplitRight() => Split(false, ActiveDocument);

    [RelayCommand]
    private void SplitDownward() => Split(true, ActiveDocument);

    /// <summary>Moves a tab to the other pane, splitting the editor first if needed.</summary>
    [RelayCommand]
    private void MoveToOtherPane(DocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc == null) return;
        if (!IsSplit) { Split(SplitDown, doc); return; }
        MoveTo(doc, 1 - doc.Pane);
    }

    private void Split(bool down, DocumentViewModel? doc)
    {
        SplitDown = down;
        if (IsSplit)
        {
            if (doc != null) MoveTo(doc, 1 - doc.Pane);
            return;
        }
        if (doc == null) return;
        if (Documents.Count < 2)
        {
            // Nothing to move without emptying the first pane: open a fresh query beside it instead.
            IsSplit = true;
            FocusedPane = 1;
            NewQuery();
            return;
        }
        foreach (var d in Documents) d.Pane = 0;
        IsSplit = true;
        MoveTo(doc, 1);
    }

    private void MoveTo(DocumentViewModel doc, int pane)
    {
        var from = doc.Pane;
        if (from == pane) return;
        var left = DocumentsIn(from).Where(d => d != doc).ToList();
        if (left.Count == 0)
        {
            // Moving the last tab out of a pane would leave it empty: merge instead.
            Unsplit();
            ActiveDocument = doc;
            return;
        }
        if (_current[from] == doc) _current[from] = left[0];
        doc.Pane = pane;
        _current[pane] = doc;
        if (ActiveDocument == doc) { FocusedPane = pane; UpdateShown(); }
        else ActiveDocument = doc;
    }

    /// <summary>Back to one pane; tabs keep their order.</summary>
    [RelayCommand]
    public void Unsplit()
    {
        if (!IsSplit) return;
        var keep = ActiveDocument != null && Documents.Contains(ActiveDocument) ? ActiveDocument : Documents.FirstOrDefault();
        foreach (var d in Documents) d.Pane = 0;
        _current[1] = null;
        _current[0] = keep;
        FocusedPane = 0;
        IsSplit = false;
        UpdateShown();
    }

    [RelayCommand]
    private void ToggleSplit()
    {
        if (IsSplit) Unsplit(); else Split(SplitDown, ActiveDocument);
    }
}
