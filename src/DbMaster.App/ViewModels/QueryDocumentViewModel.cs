using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.App.Services;
using DbMaster.Core.Completion;
using DbMaster.Core.Connections;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using DbMaster.Core.Storage;
using Material.Icons;

namespace DbMaster.App.ViewModels;

/// <summary>What the view exposes to the view model (the editor lives in the view).</summary>
public interface IQueryEditorHost
{
    string Text { get; set; }
    (string text, int offset) GetExecutableText(bool all);
    void MarkError(int offset);
    void ClearMarkers();
    void Flash(int offset, int length);
    void Insert(string text);
    void FocusEditor();
    int Caret { get; }
    /// <summary>Editing commands from the menu bar (see SqlEditor.Command).</summary>
    void EditorCommand(string name);
}

public sealed partial class MessageVm(QueryMessage m) : ObservableObject
{
    public QueryMessage Message => m;
    public string Time => m.Time.ToString("HH:mm:ss");
    public string Text => m.Text;
    public string? Detail => string.Join("\n", new[] { m.Detail is { } d ? "DETAIL: " + d : null, m.Hint is { } h ? "HINT: " + h : null, m.Where is { } w ? "CONTEXT: " + w : null, m.SqlState is { } s && m.Level == MessageLevel.Error ? "SQLSTATE: " + s : null }.Where(x => x != null));
    public bool HasDetail => !string.IsNullOrEmpty(Detail);
    public bool IsError => m.Level == MessageLevel.Error;
    public bool IsWarning => m.Level is MessageLevel.Warning or MessageLevel.Notice;
    public bool IsSuccess => m.Level == MessageLevel.Success;
    public MaterialIconKind Icon => m.Level switch
    {
        MessageLevel.Error => MaterialIconKind.AlertCircle,
        MessageLevel.Warning or MessageLevel.Notice => MaterialIconKind.AlertCircleOutline,
        MessageLevel.Success => MaterialIconKind.CheckCircle,
        _ => MaterialIconKind.InformationOutline,
    };
    public IBrush IconBrush => m.Level switch
    {
        MessageLevel.Error => Icons.Brush("#F26B6B"),
        MessageLevel.Warning or MessageLevel.Notice => Icons.Brush("#F5B547"),
        MessageLevel.Success => Icons.Brush("#3DD68C"),
        _ => Icons.Brush("#8A93A3"),
    };
}

public sealed partial class QueryDocumentViewModel : DocumentViewModel
{
    private QuerySession? _session;
    private CancellationTokenSource? _cts;
    private readonly Stopwatch _runClock = new();
    private readonly DispatcherTimer _clock;

    public ConnectionProfile? Profile { get; private set; }
    public ServerSession? Server { get; private set; }
    public IQueryEditorHost? Host { get; set; }
    public string InitialText { get; set; } = "";
    public int InitialCaret { get; set; }

    public ObservableCollection<ResultTabViewModel> Results { get; } = new();
    public ObservableCollection<MessageVm> Messages { get; } = new();
    public ObservableCollection<string> Databases { get; } = new();

    [ObservableProperty] private string? _database;
    [ObservableProperty] private object? _selectedOutput;
    [ObservableProperty] private ResultTabViewModel? _selectedResult;
    [ObservableProperty] private bool _showMessages;

    partial void OnSelectedOutputChanged(object? value)
    {
        if (value is ResultTabViewModel r) { SelectedResult = r; ShowMessages = false; }
        else if (value is "messages") { SelectedResult = null; ShowMessages = true; }
    }

    partial void OnSelectedResultChanged(ResultTabViewModel? value)
    {
        if (value != null) ShowMessages = false;
    }

    [RelayCommand]
    private void ShowMessagesTab() { SelectedResult = null; ShowMessages = true; }

    public bool HasOutput => Results.Count > 0 || Messages.Count > 0;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _elapsedText = "";
    [ObservableProperty] private string _statusMessage = "Ready";
    [ObservableProperty] private bool _autoCommit = AppServices.Settings.AutoCommitDefault;
    [ObservableProperty] private TxState _txState;
    [ObservableProperty] private string? _filePath;
    [ObservableProperty] private int _maxRows = AppServices.Settings.MaxRowsInEditor;
    [ObservableProperty] private bool _hasErrors;
    [ObservableProperty] private int _messagesCount;

    public bool InTransaction => TxState != TxState.Idle;
    public bool TxFailed => TxState == TxState.Failed;
    public string TxText => TxState switch { TxState.InTransaction => "In transaction", TxState.Failed => "Transaction failed — roll back", _ => AutoCommit ? "Auto-commit" : "Manual commit" };
    public override IBrush? AccentBrush => Profile != null ? ColorOf(Profile) : null;
    public override string? ConnectionId => Profile?.Id;
    public bool IsProduction => Profile?.IsProduction == true;
    public string ConnectionLabel => Profile == null ? "No connection" : $"{Profile.Name}";
    public bool HasConnection => Server != null;

    public QueryDocumentViewModel()
    {
        Icon = MaterialIconKind.CodeTags;
        Title = "Query";
        // only ticks while a query runs (the constructor taking a handler would start it right away)
        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _clock.Tick += (_, _) => ElapsedText = QuerySession.Fmt(_runClock.Elapsed);
        Results.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasOutput));
        Messages.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasOutput));
    }

    private (ConnectionProfile p, string? db)? _pending;

    /// <summary>Restored tabs remember their connection but only connect when first used.</summary>
    public void SetPendingConnection(ConnectionProfile p, string? db)
    {
        _pending = (p, db);
        Profile = p;
        Database = db ?? p.Database;
        Subtitle = $"{p.Name} · {Database}";
        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(ConnectionLabel));
    }

    public override void OnActivated()
    {
        if (_pending is { } pend && AppServices.Servers.IsOpen(pend.p.Id)) { _pending = null; _ = AttachAsync(pend.p, pend.db); }
    }

    public async Task AttachAsync(ConnectionProfile profile, string? database)
    {
        _pending = null;
        Profile = profile;
        try { Server = await AppServices.Servers.OpenAsync(profile); }
        catch (Exception ex)
        {
            // host unreachable, TLS or SSH failure: say so in the tab instead of failing silently
            Server = null;
            StatusMessage = "Not connected";
            AddMessage(new QueryMessage(MessageLevel.Error, $"Cannot connect to {profile.Name}: {ex.Message}"));
            return;
        }
        if (Server == null) { StatusMessage = "Not connected"; return; }
        var session = new QuerySession(Server, database ?? profile.Database) { AutoCommit = AutoCommit };
        _session = session;
        session.StateChanged += () => Dispatcher.UIThread.Post(() => { if (_session == session) TxState = session.TxState; });
        _session.Notification += (ch, payload, pid) => Dispatcher.UIThread.Post(() => AddMessage(new QueryMessage(MessageLevel.Info, $"NOTIFY {ch} (pid {pid}): {payload}")));
        Database = _session.Database;
        Subtitle = $"{profile.Name} · {Database}";
        if (!Databases.Contains(Database)) Databases.Add(Database);
        OnPropertyChanged(nameof(AccentBrush));
        OnPropertyChanged(nameof(ConnectionLabel));
        OnPropertyChanged(nameof(HasConnection));
        OnPropertyChanged(nameof(IsProduction));
        _ = LoadDatabasesAsync();
        _ = AppServices.Caches.GetAsync(Server, Database!);
    }

    private async Task LoadDatabasesAsync()
    {
        if (Server == null) return;
        try
        {
            var dbs = await new DbMaster.Core.Catalog.CatalogService(Server, Server.Profile.Database).ListDatabasesAsync();
            var current = _session?.Database ?? Database;
            _syncingDatabases = true;
            Databases.Clear();
            foreach (var d in dbs.Where(d => d.AllowConnections && !d.IsTemplate)) Databases.Add(d.Name);
            if (current != null && !Databases.Contains(current)) Databases.Add(current);
            _syncingDatabases = false;
            Database = null;
            Database = current;
        }
        catch { /* not fatal */ }
    }

    private bool _syncingDatabases;

    partial void OnDatabaseChanged(string? value)
    {
        if (_syncingDatabases) return;
        if (value == null)
        {
            // A ComboBox clears its selection while its items are replaced; keep the session's database.
            if (_session != null) Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (Database == null) Database = _session.Database; });
            return;
        }
        if (_session == null || value == _session.Database) return;
        if (IsRunning)
        {
            Dialogs.Notify("Wait for the running query to finish (or cancel it) before changing the database.", NotifyLevel.Warning);
            var current = _session.Database;
            Dispatcher.UIThread.Post(() => { _syncingDatabases = true; Database = current; _syncingDatabases = false; });
            return;
        }
        _ = SwitchDatabaseAsync(value);
    }

    private async Task SwitchDatabaseAsync(string db)
    {
        try
        {
            await _session!.ChangeDatabaseAsync(db);
            Subtitle = $"{Profile!.Name} · {db}";
            _ = AppServices.Caches.GetAsync(Server!, db);
        }
        catch (Exception ex)
        {
            Dialogs.Notify(ex.Message, NotifyLevel.Warning);
            Database = _session!.Database;
        }
    }

    partial void OnAutoCommitChanged(bool value)
    {
        if (_session != null) _session.AutoCommit = value;
        OnPropertyChanged(nameof(TxText));
    }

    partial void OnTxStateChanged(TxState value)
    {
        OnPropertyChanged(nameof(InTransaction));
        OnPropertyChanged(nameof(TxFailed));
        OnPropertyChanged(nameof(TxText));
    }

    public SchemaCache? Schema => Server != null && Database != null ? AppServices.Caches.TryGet(Server, Database) : null;

    /// <summary>Waits for the first snapshot (only slow right after connecting); null without a connection or on error.</summary>
    public async Task<SchemaCache?> LoadSchemaAsync()
    {
        if (Server == null || Database == null) return null;
        try { return await AppServices.Caches.GetAsync(Server, Database); }
        catch { return null; }
    }
    public override string? StatusText => Profile == null ? null : $"{Profile.Name} · {Database} · PostgreSQL {Server?.ServerVersion.Major}.{Server?.ServerVersion.Minor}";

    // ------------------------------------------------------------------ execution

    [RelayCommand] private Task RunStatement() => RunAsync(all: false);
    [RelayCommand] private Task RunAll() => RunAsync(all: true);

    [RelayCommand]
    private void Cancel()
    {
        _cts?.Cancel();
        StatusMessage = "Cancelling…";
    }

    [RelayCommand]
    private async Task ExplainAsync(string? mode)
    {
        if (Host == null) return;
        var (text, offset) = Host.GetExecutableText(all: false);
        if (string.IsNullOrWhiteSpace(text)) return;
        var body = text.TrimEnd().TrimEnd(';');
        var analyze = mode == "analyze";
        if (analyze && StatementClassifier.Classify(body).Kind != StatementKind.Query &&
            !await Dialogs.ConfirmAsync("EXPLAIN ANALYZE", "EXPLAIN ANALYZE executes the statement. Data changes will be rolled back only if you run it inside a transaction and roll back.", "Run anyway", danger: true))
            return;
        await Main.OpenExplainAsync(this, body, analyze);
    }

    /// <summary>Runs EXPLAIN (FORMAT JSON) in this tab's session, so transactions, temp tables and SET values apply. Returns the JSON or an error.</summary>
    public async Task<(string? Json, string? Error)> ExplainJsonAsync(string sql, bool analyze, CancellationToken ct = default)
    {
        if (IsRunning) return (null, "The query tab is busy.");
        if (_session == null)
        {
            if (Profile == null) { await Main.PickConnectionForAsync(this); if (_session == null) return (null, "No connection."); }
            else { await AttachAsync(Profile, Database); if (_session == null) return (null, "Could not connect."); }
        }
        var opts = analyze ? "ANALYZE, BUFFERS, VERBOSE, FORMAT JSON" : "VERBOSE, FORMAT JSON";
        var sink = new CollectingSink();
        IsBusy = true;
        StatusMessage = analyze ? "Explaining (analyze)…" : "Explaining…";
        try
        {
            await Task.Run(() => _session!.ExecuteAsync($"EXPLAIN ({opts}) {sql}", sink, new ExecOptions { MaxRows = 10 }, ct), ct);
        }
        finally { IsBusy = false; StatusMessage = "Ready"; }
        var err = sink.Messages.FirstOrDefault(m => m.Level == MessageLevel.Error);
        if (err != null) return (null, err.Text + (err.Detail != null ? "\n" + err.Detail : ""));
        var json = sink.Results.FirstOrDefault()?.Rows.FirstOrDefault()?[0];
        return json == null ? (null, "EXPLAIN returned no plan.") : (json, null);
    }

    public async Task RunAsync(bool all, string? overrideSql = null, int overrideOffset = 0)
    {
        if (Host == null || IsRunning) return;
        if (_session == null)
        {
            if (Profile == null) { await Main.PickConnectionForAsync(this); if (_session == null) return; }
            else { await AttachAsync(Profile, Database); if (_session == null) return; }
        }
        var (text, offset) = overrideSql != null ? (overrideSql, overrideOffset) : Host.GetExecutableText(all);
        if (string.IsNullOrWhiteSpace(text)) return;
        var statements = SqlSplitter.Split(text);
        if (statements.Count == 0) return;

        // Safety net: destructive statements and production connections.
        if (AppServices.Settings.ConfirmDestructive && Profile!.ConfirmDestructive)
        {
            var risky = statements.Select(s => StatementClassifier.Classify(s.Text)).Where(i => i.IsDestructive).ToList();
            bool prodWrite = Profile.IsProduction && statements.Any(s => StatementClassifier.Classify(s.Text).Kind is StatementKind.Dml or StatementKind.Ddl);
            if (risky.Count > 0 || prodWrite)
            {
                var msg = risky.Count > 0 ? string.Join("\n", risky.Select(r => "• " + r.Warning).Distinct()) : "This connection is tagged PRODUCTION and the script changes data or schema.";
                if (!await Dialogs.ConfirmAsync("Confirm execution", msg + "\n\nRun it?", "Run", danger: true, detail: text.Length > 2000 ? text[..2000] + "…" : text)) return;
            }
        }

        Host.ClearMarkers();
        if (!all || overrideSql != null) Host.Flash(offset, text.Length);
        Results.Clear();
        Messages.Clear();
        MessagesCount = 0;
        SelectedOutput = null;
        HasErrors = false;
        IsRunning = true;
        IsBusy = true;
        StatusMessage = statements.Count == 1 ? "Running…" : $"Running {statements.Count} statements…";
        _runClock.Restart();
        _clock.Start();
        _cts = new CancellationTokenSource();
        var sink = new UiSink(this);
        var opts = new ExecOptions { MaxRows = MaxRows, ScriptOffset = offset, StopOnError = AppServices.Settings.StopOnError };
        ExecutionSummary summary;
        try
        {
            summary = await Task.Run(() => _session!.ExecuteAsync(text, sink, opts, _cts.Token));
        }
        catch (Exception ex)
        {
            // the session was disposed or the connection broke in a way Npgsql does not report as a server error
            AddMessage(new QueryMessage(MessageLevel.Error, ex.Message));
            StatusMessage = "Failed";
            SelectedOutput = "messages";
            return;
        }
        finally
        {
            _runClock.Stop();
            _clock.Stop();
            IsRunning = false;
            IsBusy = false;
        }
        ElapsedText = QuerySession.Fmt(summary.Elapsed);
        // row batches are posted to the UI thread at background priority and may not have been applied yet: use the summary
        StatusMessage = summary.Cancelled ? "Cancelled" :
            summary.Errors > 0 ? $"Failed after {summary.StatementsRun} statement(s)" :
            Results.Count > 0 ? $"{summary.TotalRows:N0} rows · {summary.StatementsRun} statement(s)" :
            $"{summary.StatementsRun} statement(s) executed";
        if (Results.Count > 0 && summary.Errors == 0) SelectedOutput = Results[0];
        else SelectedOutput = "messages";

        AppServices.History.Add(new HistoryEntry
        {
            ConnectionId = Profile!.Id, ConnectionName = Profile.Name, Database = Database ?? "", Sql = text,
            DurationMs = summary.Elapsed.TotalMilliseconds, Rows = summary.TotalRows, Success = summary.Errors == 0 && !summary.Cancelled,
            Error = Messages.FirstOrDefault(m => m.IsError)?.Text,
        });

        if (statements.Any(s => StatementClassifier.Classify(s.Text).Kind == StatementKind.Ddl) && Server != null && Database != null)
        {
            AppServices.Caches.Invalidate(Server, Database);
            Main.Explorer.Rebuild();
        }
    }

    internal void AddMessage(QueryMessage m)
    {
        Messages.Add(new MessageVm(m));
        MessagesCount = Messages.Count;
        if (m.Level == MessageLevel.Error)
        {
            HasErrors = true;
            if (m.ScriptPosition is int pos) Host?.MarkError(pos);
        }
    }

    /// <summary>Marshals engine callbacks to the UI thread in batches.</summary>
    private sealed class UiSink(QueryDocumentViewModel vm) : IQuerySink
    {
        private readonly Dictionary<QueryResult, ResultTabViewModel> _tabs = new();

        public void ResultStarted(QueryResult result) => Dispatcher.UIThread.Post(() =>
        {
            var tab = new ResultTabViewModel(result, vm.Results.Count + 1);
            _tabs[result] = tab;
            vm.Results.Add(tab);
            if (vm.Results.Count == 1) vm.SelectedOutput = tab;
        });

        public void RowsArrived(QueryResult result, IReadOnlyList<string?[]> rows) => Dispatcher.UIThread.Post(() =>
        {
            if (_tabs.TryGetValue(result, out var t)) t.Append(rows);
        }, DispatcherPriority.Background);

        public void ResultCompleted(QueryResult result) => Dispatcher.UIThread.Post(() =>
        {
            if (!_tabs.TryGetValue(result, out var t)) return;
            t.Complete();
            if (vm.Profile != null && vm.Server != null && vm.Database != null && !result.Truncated)
                _ = t.DetectEditableAsync(new DbTarget(vm.Profile, vm.Server, vm.Database));
        }, DispatcherPriority.Background);

        public void Message(QueryMessage message) => Dispatcher.UIThread.Post(() => vm.AddMessage(message));
    }

    [RelayCommand]
    private async Task ExportFullAsync(ResultTabViewModel? tab)
    {
        tab ??= SelectedResult;
        if (tab == null || Profile == null || Server == null || Database == null) return;
        await Forms.TransferActions.ExportAsync(Main, new DbTarget(Profile, Server, Database), new(), tab.Statement, Title);
    }

    [RelayCommand]
    private async Task CommitAsync()
    {
        if (_session == null) return;
        try { await _session.CommitAsync(); AddMessage(new QueryMessage(MessageLevel.Success, "COMMIT")); }
        catch (Exception ex) { AddMessage(new QueryMessage(MessageLevel.Error, ex.Message)); }
    }

    [RelayCommand]
    private async Task RollbackAsync()
    {
        if (_session == null) return;
        try { await _session.RollbackAsync(); AddMessage(new QueryMessage(MessageLevel.Warning, "ROLLBACK")); }
        catch (Exception ex) { AddMessage(new QueryMessage(MessageLevel.Error, ex.Message)); }
    }

    [RelayCommand]
    private async Task ChangeConnectionAsync() => await Main.PickConnectionForAsync(this);

    public async Task ReattachAsync(ConnectionProfile p, string? db)
    {
        if (IsRunning) { Dialogs.Notify("Wait for the running query to finish (or cancel it) before changing the connection.", NotifyLevel.Warning); return; }
        if (_session != null)
        {
            if (_session.TxState != TxState.Idle && !await Dialogs.ConfirmAsync("Open transaction", "This tab has an open transaction. Roll it back and switch connection?", "Roll back and switch", danger: true)) return;
            await _session.DisposeAsync();
            _session = null;
        }
        TxState = TxState.Idle;
        await AttachAsync(p, db);
    }

    // ------------------------------------------------------------------ files

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (Host == null) return;
        if (FilePath == null) { await SaveAsAsync(); return; }
        try
        {
            await File.WriteAllTextAsync(FilePath, Host.Text);
            IsDirty = false;
            Dialogs.Notify($"Saved {Path.GetFileName(FilePath)}", NotifyLevel.Success);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Save", ex.Message); }
    }

    [RelayCommand]
    public async Task SaveAsAsync()
    {
        if (Host == null) return;
        var path = await Dialogs.SaveFileAsync("Save SQL", (Title.EndsWith(".sql") ? Title : Title + ".sql"), ("SQL", new[] { "*.sql" }));
        if (path == null) return;
        try { await File.WriteAllTextAsync(path, Host.Text); }
        catch (Exception ex) { await Dialogs.ErrorAsync("Save", ex.Message); return; }
        FilePath = path;
        Title = Path.GetFileName(path);
        IsDirty = false;
    }

    public override async Task<bool> CanCloseAsync()
    {
        if (TxState != TxState.Idle && !await Dialogs.ConfirmAsync("Open transaction", "This tab has an uncommitted transaction. Close and roll it back?", "Roll back and close", danger: true))
            return false;
        if (IsDirty && FilePath != null && !await Dialogs.ConfirmAsync("Unsaved changes", $"Close {Title} without saving?", "Close without saving", danger: true))
            return false;
        return true;
    }

    public override async Task OnClosedAsync()
    {
        _cts?.Cancel();
        if (_session != null) await _session.DisposeAsync();
    }

    public override SavedTab? ToSavedTab() => new()
    {
        Kind = "query", ConnectionId = Profile?.Id, Database = Database, Title = Title, Text = Host?.Text ?? InitialText, FilePath = FilePath, Caret = Host?.Caret ?? 0,
    };
}
