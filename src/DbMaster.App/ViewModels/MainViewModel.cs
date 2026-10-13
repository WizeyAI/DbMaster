using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Settings;
using DbMaster.Core.Storage;
using Material.Icons;

namespace DbMaster.App.ViewModels;

public sealed partial class ToastVm(string text, NotifyLevel level) : ObservableObject
{
    public string Text { get; } = text;
    public NotifyLevel Level { get; } = level;
    public MaterialIconKind Icon => Level switch { NotifyLevel.Success => MaterialIconKind.CheckCircle, NotifyLevel.Warning => MaterialIconKind.AlertCircleOutline, NotifyLevel.Error => MaterialIconKind.AlertCircle, _ => MaterialIconKind.InformationOutline };
    public Avalonia.Media.IBrush Brush => Level switch { NotifyLevel.Success => Icons.Brush("#3DD68C"), NotifyLevel.Warning => Icons.Brush("#F5B547"), NotifyLevel.Error => Icons.Brush("#F26B6B"), _ => Icons.Brush("#4F8CFF") };
}

public sealed partial class MainViewModel : ObservableObject
{
    public ExplorerViewModel Explorer { get; }
    public ObservableCollection<DocumentViewModel> Documents { get; } = new();
    public ObservableCollection<ToastVm> Toasts { get; } = new();
    public CommandPaletteViewModel Palette { get; }
    private readonly Stack<SavedTab> _closed = new();
    private readonly DispatcherTimer _autosave;

    [ObservableProperty] private DocumentViewModel? _activeDocument;
    [ObservableProperty] private string _statusText = "Ready";
    [ObservableProperty] private bool _isExplorerVisible = true;
    [ObservableProperty] private string _memoryText = "";

    public bool HasDocuments => Documents.Count > 0;
    public string DataFolder => AppPaths.DataDir;
    public string Version => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "";

    public MainViewModel()
    {
        Explorer = new ExplorerViewModel(this);
        Forms.MainHolder.Main = this;
        Palette = new CommandPaletteViewModel(this);
        Dialogs.Notified += (text, level) =>
        {
            var t = new ToastVm(text, level);
            Toasts.Add(t);
            DispatcherTimer.RunOnce(() => Toasts.Remove(t), TimeSpan.FromSeconds(level == NotifyLevel.Error ? 8 : 4));
        };
        Documents.CollectionChanged += OnDocumentsChanged;
        _autosave = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
        _autosave.Tick += (_, _) =>
        {
            SaveSession(inBackground: true);
            MemoryText = $"{GC.GetTotalMemory(false) / (1024 * 1024)} MB";
        };
    }

    public void Start()
    {
        Explorer.LoadConnections();
        if (AppServices.Settings.RestoreSession) RestoreSession();
        _autosave.Start();
        ApplyTheme();
    }

    partial void OnActiveDocumentChanged(DocumentViewModel? oldValue, DocumentViewModel? newValue)
    {
        if (oldValue != null)
        {
            oldValue.IsActive = false;
            oldValue.PropertyChanged -= OnActiveDocumentPropertyChanged;
        }
        if (newValue != null)
        {
            newValue.IsActive = true;
            newValue.PropertyChanged += OnActiveDocumentPropertyChanged;
            _current[newValue.Pane] = newValue;
            FocusedPane = newValue.Pane;
            UpdateShown();
            newValue.OnActivated();
        }
        StatusText = newValue?.StatusText ?? "Ready";
    }

    /// <summary>Keeps the status bar in step with the active document (row counts, timings, listener state...).</summary>
    private void OnActiveDocumentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.StatusText) && sender == ActiveDocument)
            StatusText = ActiveDocument?.StatusText ?? "Ready";
    }

    // ------------------------------------------------------------------ documents

    public T Add<T>(T doc) where T : DocumentViewModel
    {
        doc.Main = this;
        doc.Pane = IsSplit ? FocusedPane : 0;
        int at = ActiveDocument != null ? Documents.IndexOf(ActiveDocument) + 1 : Documents.Count;
        Documents.Insert(Math.Clamp(at, 0, Documents.Count), doc);
        ActiveDocument = doc;
        return doc;
    }

    [RelayCommand]
    private void NewQueryTab() => NewQuery();

    public QueryDocumentViewModel NewQuery()
    {
        var node = Explorer.Selected;
        var profile = node?.Profile ?? (ActiveDocument switch
        {
            QueryDocumentViewModel q => q.Profile,
            TableDocumentViewModel t => t.Target.Profile,
            ObjectDocumentViewModel o => o.Target.Profile,
            _ => null,
        }) ?? AppServices.Connections.Profiles.FirstOrDefault(p => AppServices.Servers.IsOpen(p.Id));
        string? db = node?.Database ?? (ActiveDocument as QueryDocumentViewModel)?.Database ?? (ActiveDocument as TableDocumentViewModel)?.Target.Database;
        return OpenQuery(profile, db, "");
    }

    public QueryDocumentViewModel OpenQuery(ConnectionProfile? profile, string? database, string text, string? title = null)
    {
        var count = Documents.OfType<QueryDocumentViewModel>().Count() + 1;
        var doc = Add(new QueryDocumentViewModel { InitialText = text, Title = title ?? $"Query {count}" });
        if (profile != null) _ = doc.AttachAsync(profile, database);
        return doc;
    }

    public async Task OpenTableAsync(DbTarget target, DbObject obj, string? where = null)
    {
        if (where == null)
        {
            var existing = Documents.OfType<TableDocumentViewModel>().FirstOrDefault(d => d.Target.Profile.Id == target.Profile.Id && d.Target.Database == target.Database && d.Object.Oid == obj.Oid);
            if (existing != null) { ActiveDocument = existing; return; }
        }
        var doc = Add(CreateTableDocument(target, obj, where));
        await doc.InitializeAsync();
    }

    /// <summary>Factory so later phases can substitute an editable table document.</summary>
    public static Func<DbTarget, DbObject, string?, TableDocumentViewModel> CreateTableDocument { get; set; } = (t, o, w) => new TableDocumentViewModel(t, o, w);

    public async Task OpenObjectAsync(DbTarget target, DbObject obj)
    {
        var existing = Documents.OfType<ObjectDocumentViewModel>().FirstOrDefault(d => d.Target.Profile.Id == target.Profile.Id && d.Target.Database == target.Database && d.Object.Kind == obj.Kind && d.Object.Oid == obj.Oid && d.Object.Name == obj.Name);
        if (existing != null) { ActiveDocument = existing; return; }
        var doc = Add(CreateObjectDocument(target, obj));
        await doc.LoadAsync();
    }

    public static Func<DbTarget, DbObject, ObjectDocumentViewModel> CreateObjectDocument { get; set; } = (t, o) => new ObjectDocumentViewModel(t, o);

    [RelayCommand]
    public void OpenHistory()
    {
        var existing = Documents.OfType<HistoryDocumentViewModel>().FirstOrDefault();
        if (existing != null) { ActiveDocument = existing; existing.Reload(); return; }
        Add(new HistoryDocumentViewModel()).Reload();
    }

    /// <summary>Phase 1: textual EXPLAIN in the same tab. (Replaced by the visual plan viewer later.)</summary>
    public static Func<MainViewModel, QueryDocumentViewModel, string, bool, Task> ExplainHandler { get; set; } = async (main, q, sql, analyze) =>
    {
        var prefix = analyze ? "EXPLAIN (ANALYZE, BUFFERS, VERBOSE) " : "EXPLAIN (VERBOSE) ";
        await q.RunAsync(false, prefix + sql, 0);
    };

    public Task OpenExplainAsync(QueryDocumentViewModel q, string sql, bool analyze) => ExplainHandler(this, q, sql, analyze);

    [RelayCommand]
    public async Task CloseDocumentAsync(DocumentViewModel? doc)
    {
        doc ??= ActiveDocument;
        if (doc == null || !await doc.CanCloseAsync()) return;
        if (doc.ToSavedTab() is { } saved) _closed.Push(saved);
        var pane = doc.Pane;
        var paneDocs = DocumentsIn(pane);
        int i = paneDocs.IndexOf(doc);
        var wasActive = ActiveDocument == doc;
        try
        {
            Documents.Remove(doc);
            paneDocs.Remove(doc);
            if (_current[pane] == doc) _current[pane] = paneDocs.Count == 0 ? null : paneDocs[Math.Clamp(i - 1, 0, paneDocs.Count - 1)];
            // the tab to show next: the pane's new current one, else the other pane's, else anything left
            var next = wasActive || ActiveDocument == null ? _current[pane] ?? _current[1 - pane] ?? Documents.FirstOrDefault() : ActiveDocument;
            if (IsSplit && paneDocs.Count == 0)
            {
                ActiveDocument = next; // Unsplit keeps the active document, which must not be the one just closed
                Unsplit();
            }
            if (ActiveDocument == doc || ActiveDocument == null) ActiveDocument = next;
            UpdateShown();
        }
        finally
        {
            // always release the tab's connection, even if a view handler failed above
            await doc.OnClosedAsync();
        }
    }

    [RelayCommand]
    private async Task CloseOthersAsync(DocumentViewModel? keep)
    {
        keep ??= ActiveDocument;
        foreach (var d in Documents.Where(d => d != keep && !d.IsPinned).ToList()) await CloseDocumentAsync(d);
    }

    [RelayCommand]
    private async Task CloseAllAsync()
    {
        foreach (var d in Documents.Where(d => !d.IsPinned).ToList()) await CloseDocumentAsync(d);
    }

    [RelayCommand]
    private void ReopenClosed()
    {
        if (_closed.Count == 0) return;
        RestoreTab(_closed.Pop());
    }

    [RelayCommand]
    private void NextDocument(string? dir)
    {
        var docs = DocumentsIn(FocusedPane);
        if (docs.Count == 0) return;
        int i = ActiveDocument == null ? 0 : Math.Max(0, docs.IndexOf(ActiveDocument));
        i = (i + (dir == "-1" ? -1 : 1) + docs.Count) % docs.Count;
        ActiveDocument = docs[i];
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        var path = await Dialogs.OpenFileAsync("Open SQL file", ("SQL", new[] { "*.sql", "*.psql", "*.pgsql", "*.txt" }));
        if (path == null) return;
        var info = new FileInfo(path);
        if (info.Length > 20 * 1024 * 1024)
        {
            if (await Dialogs.ConfirmAsync("Large file", $"{Path.GetFileName(path)} is {info.Length / (1024 * 1024)} MB. Run it as a script without loading it in the editor?", "Open script runner"))
            {
                await ScriptRunnerHandler(this, path);
                return;
            }
        }
        var text = await File.ReadAllTextAsync(path);
        var doc = OpenQuery(CurrentProfile(), CurrentDatabase(), text, Path.GetFileName(path));
        doc.FilePath = path;
    }

    public static Func<MainViewModel, string, Task> ScriptRunnerHandler { get; set; } = (_, _) => Dialogs.InfoAsync("Script runner", "The streaming script runner arrives in a later phase.");

    public ConnectionProfile? CurrentProfile() => ActiveDocument switch
    {
        QueryDocumentViewModel q => q.Profile,
        TableDocumentViewModel t => t.Target.Profile,
        ObjectDocumentViewModel o => o.Target.Profile,
        _ => Explorer.Selected?.Profile,
    };

    public string? CurrentDatabase() => ActiveDocument switch
    {
        QueryDocumentViewModel q => q.Database,
        TableDocumentViewModel t => t.Target.Database,
        ObjectDocumentViewModel o => o.Target.Database,
        _ => Explorer.Selected?.Database,
    };

    public DbTarget? CurrentTarget()
    {
        var p = CurrentProfile();
        if (p == null) return null;
        var s = AppServices.Servers.Get(p.Id);
        return s == null ? null : new DbTarget(p, s, CurrentDatabase() ?? p.Database);
    }

    // ------------------------------------------------------------------ connections

    [RelayCommand]
    public async Task NewConnectionAsync()
    {
        var profile = await ConnectionEditorViewModel.ShowAsync(null);
        if (profile == null) return;
        AppServices.Connections.Upsert(profile);
        Explorer.AddOrUpdateConnection(profile);
        var node = Explorer.Roots.FirstOrDefault(r => r.Profile.Id == profile.Id);
        if (node != null) { Explorer.Selected = node; await Explorer.ExpandAsync(node); }
    }

    public async Task EditConnectionAsync(ConnectionProfile p)
    {
        var edited = await ConnectionEditorViewModel.ShowAsync(p);
        if (edited == null) return;
        AppServices.Connections.Upsert(edited);
        if (AppServices.Servers.IsOpen(edited.Id)) await AppServices.Servers.CloseAsync(edited.Id);
        Explorer.AddOrUpdateConnection(edited);
    }

    public async Task DeleteConnectionAsync(ConnectionProfile p)
    {
        if (!await Dialogs.ConfirmAsync("Delete connection", $"Delete the connection \"{p.Name}\"? This does not touch the database.", "Delete", danger: true)) return;
        await AppServices.Servers.CloseAsync(p.Id);
        AppServices.Connections.Remove(p.Id);
        Explorer.RemoveConnection(p.Id);
    }

    public void DuplicateConnection(ConnectionProfile p)
    {
        var c = p.Clone();
        c.Id = Guid.NewGuid().ToString("N");
        c.Name = p.Name + " (copy)";
        AppServices.Connections.Upsert(c);
        Explorer.AddOrUpdateConnection(c);
    }

    public async Task PickConnectionForAsync(QueryDocumentViewModel q)
    {
        var profiles = AppServices.Connections.Profiles;
        if (profiles.Count == 0) { await NewConnectionAsync(); profiles = AppServices.Connections.Profiles; if (profiles.Count == 0) return; }
        Palette.OpenConnectionPicker(async p => await q.ReattachAsync(p, null));
    }

    // ------------------------------------------------------------------ theme

    [RelayCommand]
    private void ToggleTheme()
    {
        var s = AppServices.Settings;
        var current = Application.Current!.ActualThemeVariant;
        s.Theme = current == ThemeVariant.Dark ? ThemeMode.Light : ThemeMode.Dark;
        AppServices.ApplySettings();
    }

    public static void ApplyTheme() => Appearance.Apply();

    [RelayCommand] private void ToggleExplorer() => IsExplorerVisible = !IsExplorerVisible;
    [RelayCommand] private void OpenPalette() => Palette.Open("");
    [RelayCommand] private void OpenCommands() => Palette.Open(">");

    [RelayCommand]
    private async Task OpenSettingsAsync() => await SettingsHandler(this);
    public static Func<MainViewModel, Task> SettingsHandler { get; set; } = _ => Dialogs.InfoAsync("Settings", $"Settings are stored in {AppPaths.File("settings.json")}.");

    [RelayCommand]
    private async Task AboutAsync() => await Dialogs.InfoAsync("DbMaster " + Version,
        $"A fast PostgreSQL manager for Windows.\n\nData folder: {AppPaths.DataDir}\n{(AppPaths.IsPortable ? "Running in portable mode." : "Running from a read-only location; data is stored in your profile.")}\n\n.NET {Environment.Version} · Avalonia · Npgsql");

    // ------------------------------------------------------------------ session

    private string? _savedSession;
    private Task _sessionWrite = Task.CompletedTask;

    /// <summary>Writes the session now (on exit), after any autosave still in flight.</summary>
    public void SaveSession() => SaveSession(inBackground: false);

    /// <summary>
    /// Autosave: nothing is written while the session is unchanged, and the file is written off the UI thread, so
    /// a slow disk, a synced folder or an antivirus scan of the data folder never stalls the window.
    /// </summary>
    private void SaveSession(bool inBackground)
    {
        try
        {
            var json = CaptureSession().ToJson();
            if (json == _savedSession) return;
            _savedSession = json;
            if (inBackground)
                _sessionWrite = _sessionWrite.ContinueWith(_ => { try { SessionState.SaveJson(json); } catch { _savedSession = null; /* write again next time */ } }, TaskScheduler.Default);
            else
            {
                try { _sessionWrite.Wait(TimeSpan.FromSeconds(5)); } catch { /* the background write failed: write again below */ }
                SessionState.SaveJson(json);
            }
        }
        catch { _savedSession = null; /* never block on autosave */ }
    }

    /// <summary>Open tabs, split layout and expanded connections as they are now.</summary>
    public SessionState CaptureSession() => new()
    {
        Tabs = Documents.Select(d => d.ToSavedTab() is { } t ? Also(t, x => x.Pane = IsSplit ? d.Pane : 0) : null).Where(t => t != null).Cast<SavedTab>().ToList(),
        ActiveIndex = ActiveDocument == null ? 0 : Documents.Where(d => d.ToSavedTab() != null).ToList().IndexOf(ActiveDocument),
        ExpandedConnections = Explorer.Roots.Where(r => r.IsExpanded).Select(r => r.Profile.Id).ToList(),
        Split = !IsSplit ? "" : SplitDown ? "down" : "right",
        SplitRatio = SplitRatio,
    };

    private void RestoreSession() => RestoreSession(SessionState.Load());

    public void RestoreSession(SessionState st)
    {
        bool split = st.Split is "right" or "down" && st.Tabs.Any(t => t.Pane == 1) && st.Tabs.Any(t => t.Pane == 0);
        if (split)
        {
            SplitDown = st.Split == "down";
            SplitRatio = Math.Clamp(st.SplitRatio, 0.15, 0.85);
            IsSplit = true;
        }
        // query tabs open at once, table tabs after their server answers: each saved tab carries its own pane and
        // whether it was active, instead of matching documents to tabs by position
        DocumentViewModel? active = null;
        for (int k = 0; k < st.Tabs.Count; k++)
        {
            var doc = RestoreTab(st.Tabs[k], split ? st.Tabs[k].Pane : 0, k == st.ActiveIndex);
            if (doc != null && k == st.ActiveIndex) active = doc;
        }
        if (split)
        {
            _current[1] = DocumentsIn(1).FirstOrDefault();
            _current[0] = DocumentsIn(0).FirstOrDefault();
        }
        if (active != null) ActiveDocument = active;
        else if (Documents.Count > 0) ActiveDocument = Documents[Math.Clamp(st.ActiveIndex, 0, Documents.Count - 1)]; // a table tab that was active takes over once it opens
        if (ActiveDocument != null)
        {
            _current[IsSplit ? ActiveDocument.Pane : 0] = ActiveDocument;
            FocusedPane = IsSplit ? ActiveDocument.Pane : 0;
        }
        UpdateShown();
    }

    private DocumentViewModel? RestoreTab(SavedTab t, int pane = 0, bool active = false)
    {
        var p = t.ConnectionId == null ? null : AppServices.Connections.Profiles.FirstOrDefault(x => x.Id == t.ConnectionId);
        switch (t.Kind)
        {
            case "query":
                var doc = Add(new QueryDocumentViewModel { InitialText = t.Text ?? "", Title = t.Title ?? "Query", FilePath = t.FilePath, InitialCaret = t.Caret });
                if (p != null) doc.SetPendingConnection(p, t.Database);
                PlaceRestored(doc, pane);
                return doc;
            case "table" when p != null && t.Schema != null && t.ObjectName != null:
                _ = RestoreTableAsync(p, t, pane, active);
                break;
        }
        return null;
    }

    private void PlaceRestored(DocumentViewModel doc, int pane)
    {
        doc.Pane = IsSplit ? pane : 0;
        if (IsSplit) _current[doc.Pane] ??= doc;
    }

    private async Task RestoreTableAsync(ConnectionProfile p, SavedTab t, int pane, bool active)
    {
        try
        {
            var s = await AppServices.Servers.OpenAsync(p);
            if (s == null) return;
            var rel = await new CatalogService(s, t.Database ?? p.Database).ResolveRelationAsync(t.Schema!, t.ObjectName!);
            if (rel == null) return;
            var before = ActiveDocument;
            await OpenTableAsync(new DbTarget(p, s, t.Database ?? p.Database), rel);
            if (ActiveDocument is { } doc && doc != before)
            {
                PlaceRestored(doc, pane);
                // opening a tab activates it; a tab that was not the active one hands activation back
                if (!active && before != null && Documents.Contains(before)) ActiveDocument = before;
                UpdateShown();
            }
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    public async Task ShutdownAsync()
    {
        SaveSession();
        foreach (var d in Documents.ToList()) { try { await d.OnClosedAsync(); } catch { } }
        await AppServices.Servers.CloseAllAsync();
    }
}
