using System.Collections.ObjectModel;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Controls.Data;
using DbMaster.Wpf.Forms;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using DbMaster.Core.Admin;
using DbMaster.Core.Catalog;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;

namespace DbMaster.Wpf.Admin;

public sealed record MonitorPage(string Key, string Title, IconKind Icon);

public sealed partial class KpiTile : ObservableObject
{
    public string Title { get; init; } = "";
    [ObservableProperty] private string _value = "–";
    [ObservableProperty] private string? _sub;
    [ObservableProperty] private bool _warn;
}

public sealed partial class MonitorViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public AdminService Admin { get; }
    private QuerySession? _session;
    private readonly DispatcherTimer _timer;
    private bool _busy;
    private bool _closed;
    private ServerSample? _prev;

    public List<MonitorPage> Pages { get; } = new()
    {
        new("dashboard", "Dashboard", IconKind.MonitorDashboard),
        new("activity", "Activity", IconKind.Pulse),
        new("locks", "Locks", IconKind.LockOutline),
        new("statements", "Top statements", IconKind.ChartBar),
        new("progress", "Running maintenance", IconKind.ProgressClock),
        new("tables", "Table health", IconKind.TableLarge),
        new("indexes", "Index health", IconKind.SortAscending),
        new("settings", "Configuration", IconKind.Cog),
        new("hba", "Client auth (pg_hba)", IconKind.ShieldLock),
        new("roles", "Roles", IconKind.AccountGroup),
        new("privileges", "Privilege matrix", IconKind.ShieldAccount),
        new("replication", "Replication", IconKind.SourceBranch),
        new("logs", "Server log", IconKind.FileDocumentOutline),
        new("server", "Server info", IconKind.InformationOutline),
    };
    public int[] Intervals { get; } = { 1, 2, 5, 10, 30 };
    public ObservableCollection<KpiTile> Tiles { get; } = new();
    public ObservableCollection<string> Roles { get; } = new();
    public ObservableCollection<string> Schemas { get; } = new();
    public ObservableCollection<string> LogFiles { get; } = new();

    [ObservableProperty] private MonitorPage _selectedPage;
    [ObservableProperty] private bool _autoRefresh = true;
    [ObservableProperty] private int _interval = 2;
    [ObservableProperty] private ListGridSource? _pageSource;
    [ObservableProperty] private ListGridSource? _databases;
    [ObservableProperty] private string _pageStatus = "";
    [ObservableProperty] private string? _pageError;
    [ObservableProperty] private string _quickFilter = "";
    [ObservableProperty] private bool _showIdle;
    [ObservableProperty] private bool _showSystem;
    [ObservableProperty] private string _statementsOrder = "total";
    [ObservableProperty] private bool _statementsMissing;
    [ObservableProperty] private string? _privilegeRole;
    [ObservableProperty] private string? _privilegeSchema;
    [ObservableProperty] private string? _logFile;
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private string _replicationView = "Replicas";
    public string[] StatementOrders { get; } = { "total", "mean", "calls", "rows", "io" };
    public string[] ReplicationViews { get; } = { "Replicas", "Slots", "Subscriptions", "Publications" };

    public bool IsDashboard => SelectedPage.Key == "dashboard";
    public bool IsGridPage => !IsDashboard && SelectedPage.Key != "logs";
    public bool IsLogs => SelectedPage.Key == "logs";
    public string Page => SelectedPage.Key;
    public override Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;
    public override string? StatusText => $"{Target.Profile.Name} · monitor";

    /// <summary>Raised on the UI thread with (previous, current, seconds between).</summary>
    public event Action<ServerSample, ServerSample, double>? Sampled;

    public MonitorViewModel(DbTarget target)
    {
        Target = target;
        Admin = new AdminService(target.Server, target.Database);
        _selectedPage = Pages[0];
        Title = "Monitor · " + target.Profile.Name;
        Icon = IconKind.MonitorDashboard;
        Subtitle = target.Label;
        foreach (var t in new[] { "Transactions / s", "Sessions", "Cache hit", "Longest query", "Blocked", "Rollbacks / s", "Databases size", "Uptime" })
            Tiles.Add(new KpiTile { Title = t });
        _timer = new DispatcherTimer(DispatcherPriority.Background, UiThread.Dispatcher) { Interval = TimeSpan.FromSeconds(_interval) };
        _timer.Tick += async (_, _) => await TickAsync();
    }

    public async Task StartAsync()
    {
        _session = new QuerySession(Target.Server, Target.Database);
        await TickAsync();
        if (AutoRefresh && !_closed) _timer.Start();
        try
        {
            var cat = new CatalogService(Target.Server, Target.Database);
            foreach (var r in await cat.ListRolesAsync()) if (!r.Name.StartsWith("pg_")) Roles.Add(r.Name);
            foreach (var s in await cat.ListSchemasAsync(false)) Schemas.Add(s.Name);
            PrivilegeRole = Roles.FirstOrDefault(r => r == Target.Server.CurrentUser) ?? Roles.FirstOrDefault();
            PrivilegeSchema = Schemas.Contains("public") ? "public" : Schemas.FirstOrDefault();
        }
        catch { }
    }

    partial void OnAutoRefreshChanged(bool value) { if (value && !_closed) _timer.Start(); else _timer.Stop(); }
    partial void OnIntervalChanged(int value) => _timer.Interval = TimeSpan.FromSeconds(Math.Max(1, value));
    partial void OnSelectedPageChanged(MonitorPage value)
    {
        OnPropertyChanged(nameof(IsDashboard));
        OnPropertyChanged(nameof(IsGridPage));
        OnPropertyChanged(nameof(IsLogs));
        OnPropertyChanged(nameof(Page));
        PageSource = null;
        PageError = null;
        StatementsMissing = false;
        _ = RefreshPageAsync();
    }
    partial void OnShowIdleChanged(bool value) => _ = RefreshPageAsync();
    partial void OnShowSystemChanged(bool value) => _ = RefreshPageAsync();
    partial void OnStatementsOrderChanged(string value) => _ = RefreshPageAsync();
    partial void OnPrivilegeRoleChanged(string? value) => _ = RefreshPageAsync();
    partial void OnPrivilegeSchemaChanged(string? value) => _ = RefreshPageAsync();
    partial void OnReplicationViewChanged(string value) { PageSource = null; _ = RefreshPageAsync(); }
    partial void OnLogFileChanged(string? value) => _ = LoadLogAsync();
    partial void OnQuickFilterChanged(string value) { if (PageSource != null) PageSource.QuickFilter = value; }

    private bool AutoRefreshes => Page is "dashboard" or "activity" or "locks" or "progress";

    private async Task TickAsync()
    {
        if (_busy || _closed || !IsActive && _prev != null) return;
        _busy = true;
        try
        {
            if (IsDashboard || _prev == null) await SampleAsync();
            if (AutoRefreshes && !IsDashboard) await RefreshPageAsync();
        }
        finally { _busy = false; }
    }

    private async Task SampleAsync()
    {
        try
        {
            var cur = await Task.Run(() => Admin.SampleAsync());
            if (_prev != null)
            {
                var dt = Math.Max(0.2, (cur.At - _prev.At).TotalSeconds);
                UpdateTiles(_prev, cur, dt);
                Sampled?.Invoke(_prev, cur, dt);
            }
            else UpdateTiles(cur, cur, 1);
            _prev = cur;
            if (Databases == null || DateTime.Now.Second % 10 == 0)
            {
                var dbs = await Admin.DatabasesAsync();
                var rows = dbs.Select(d => new string?[] { d.Name, TableDocumentViewModel.FormatBytes(d.Size), d.Connections.ToString(), d.Commits.ToString("N0"), d.HitRatio.ToString("0.00") + " %" }).ToList();
                if (Databases == null)
                    Databases = new ListGridSource(new[] { "Database", "Size", "Connections", "Commits", "Cache hit" }.Select((c, i) => new GridColumn { Name = c, TypeName = i is 2 ? "bigint" : "text", TypeOid = i is 2 ? 20u : 25u }).ToList(), rows);
                else Databases.ReplaceRows(rows);
            }
            PageError = null;
        }
        catch (Exception ex) { PageError = ex.Message; }
    }

    private void UpdateTiles(ServerSample p, ServerSample c, double dt)
    {
        double rate(long a, long b) => Math.Max(0, (b - a) / dt);
        var tps = rate(p.XactCommit + p.XactRollback, c.XactCommit + c.XactRollback);
        var hitD = (c.BlksHit - p.BlksHit) + (c.BlksRead - p.BlksRead);
        var hit = hitD > 0 ? 100.0 * (c.BlksHit - p.BlksHit) / hitD : c.BlksHit + c.BlksRead > 0 ? 100.0 * c.BlksHit / (c.BlksHit + c.BlksRead) : 100;
        Tiles[0].Value = tps.ToString(tps >= 100 ? "N0" : "0.0");
        Tiles[0].Sub = "commits + rollbacks";
        Tiles[1].Value = $"{c.Total}";
        Tiles[1].Sub = $"{c.Active} active · {c.IdleInTx} idle in tx · max {c.MaxConnections}";
        Tiles[1].Warn = c.Total > c.MaxConnections * 0.8;
        Tiles[2].Value = $"{hit:0.0} %";
        Tiles[2].Sub = "buffer cache";
        Tiles[2].Warn = hit < 90;
        Tiles[3].Value = c.LongestQuerySeconds < 1 ? "<1 s" : QuerySession.Fmt(TimeSpan.FromSeconds(c.LongestQuerySeconds));
        Tiles[3].Sub = c.LongestTxSeconds > 1 ? $"oldest tx {QuerySession.Fmt(TimeSpan.FromSeconds(c.LongestTxSeconds))}" : "no long transactions";
        Tiles[3].Warn = c.LongestQuerySeconds > 60 || c.LongestTxSeconds > 600;
        Tiles[4].Value = c.BlockedSessions.ToString();
        Tiles[4].Sub = $"{c.Waiting} waiting on locks · {c.Locks} locks";
        Tiles[4].Warn = c.BlockedSessions > 0;
        var rb = rate(p.XactRollback, c.XactRollback);
        Tiles[5].Value = rb.ToString("0.0");
        Tiles[5].Sub = $"{c.Deadlocks} deadlocks total";
        Tiles[5].Warn = c.Deadlocks > p.Deadlocks;
        Tiles[6].Value = TableDocumentViewModel.FormatBytes(c.TotalSizeBytes);
        Tiles[6].Sub = c.InRecovery ? "standby (read-only)" : "primary";
        var up = DateTime.Now - c.StartedAt;
        Tiles[7].Value = up.TotalDays >= 1 ? $"{(int)up.TotalDays}d {up.Hours}h" : $"{up.Hours}h {up.Minutes}m";
        Tiles[7].Sub = "since " + c.StartedAt.ToString("yyyy-MM-dd HH:mm");
    }

    private string? PageSql() => Page switch
    {
        "activity" => $@"select a.pid, a.datname as database, a.usename as ""user"", a.application_name as application, coalesce(host(a.client_addr), 'local') as client,
       a.state, coalesce(a.wait_event_type || ': ' || a.wait_event, '') as waiting_on,
       case when a.state = 'active' then date_trunc('second', now() - a.query_start) end as running_for,
       date_trunc('second', now() - a.xact_start) as tx_age,
       nullif(array_to_string(pg_blocking_pids(a.pid), ', '), '') as blocked_by, a.backend_type, a.query
from pg_stat_activity a where a.pid <> pg_backend_pid()
{(ShowIdle ? "" : "and coalesce(a.state, '') <> 'idle'")} {(ShowSystem ? "" : "and a.backend_type = 'client backend'")}
order by a.state = 'active' desc, a.query_start nulls last",
        "locks" => @"select w.pid as blocked_pid, w.usename as blocked_user, date_trunc('second', now() - w.query_start) as waiting_for,
       b.pid as blocking_pid, b.usename as blocking_user, b.state as blocking_state, date_trunc('second', now() - b.xact_start) as blocking_tx_age,
       w.query as blocked_query, b.query as blocking_query
from pg_stat_activity w cross join lateral unnest(pg_blocking_pids(w.pid)) bp(pid) join pg_stat_activity b on b.pid = bp.pid
order by waiting_for desc",
        "statements" => StatementsMissing ? null : Admin.StatementsSql(StatementsOrder, 200),
        "progress" => @"select pid, 'VACUUM' as command, relid::regclass::text as relation, phase, round(100.0 * heap_blks_scanned / nullif(heap_blks_total, 0), 1) as pct from pg_stat_progress_vacuum
union all select pid, command, relid::regclass::text, phase, round(100.0 * blocks_done / nullif(blocks_total, 0), 1) from pg_stat_progress_create_index
union all select pid, command, relid::regclass::text, phase, round(100.0 * heap_blks_scanned / nullif(heap_blks_total, 0), 1) from pg_stat_progress_cluster"
            + (Target.Server.ServerVersionNum >= 130000 ? "\nunion all select pid, 'ANALYZE', relid::regclass::text, phase, round(100.0 * sample_blks_scanned / nullif(sample_blks_total, 0), 1) from pg_stat_progress_analyze" : ""),
        "tables" => AdminService.TableHealthSql,
        "indexes" => AdminService.IndexHealthSql,
        "settings" => "select name, setting, coalesce(unit, '') as unit, category, short_desc as description, context, source, case when pending_restart then 'RESTART NEEDED' else '' end as pending from pg_settings order by category, name",
        "hba" => AdminService.HbaSql,
        "roles" => AdminService.RolesOverviewSql,
        "privileges" => PrivilegeRole != null && PrivilegeSchema != null ? Admin.PrivilegeMatrixSql(PrivilegeRole, PrivilegeSchema) : null,
        "replication" => ReplicationView switch
        {
            "Slots" => AdminService.SlotsSql,
            "Subscriptions" => "select subname, pid, received_lsn, latest_end_lsn, last_msg_receipt_time, latest_end_time from pg_stat_subscription",
            "Publications" => "select p.pubname, p.puballtables, p.pubinsert, p.pubupdate, p.pubdelete, (select count(*) from pg_publication_tables t where t.pubname = p.pubname) as tables from pg_publication p",
            _ => AdminService.ReplicationSql,
        },
        "server" => AdminService.ServerInfoSql,
        _ => null,
    };

    [RelayCommand]
    public async Task RefreshPageAsync()
    {
        var session = _session;
        if (session == null || _closed) return;
        if (IsDashboard) { await SampleAsync(); return; }
        if (IsLogs) { await LoadLogFilesAsync(); return; }
        if (Page == "statements")
        {
            StatementsMissing = !await Admin.HasPgStatStatementsAsync();
            if (StatementsMissing) { PageSource = null; PageStatus = ""; return; }
        }
        var sql = PageSql();
        if (sql == null) { PageSource = null; return; }
        var page = Page;
        try
        {
            var sink = await Task.Run(() => session.RunInternalAsync(sql));
            if (page != Page) return;
            var err = sink.Messages.FirstOrDefault(m => m.Level == MessageLevel.Error);
            if (err != null) { PageError = err.Text + (err.SqlState == "42501" ? "\nThis view needs more privileges (superuser or pg_monitor / pg_read_all_settings)." : ""); return; }
            PageError = null;
            var r = sink.Results.FirstOrDefault();
            if (r == null) return;
            if (PageSource != null && PageSource.Columns.Select(c => c.Name).SequenceEqual(r.Columns.Select(c => c.Name)))
                PageSource.ReplaceRows(r.Rows);
            else
            {
                PageSource = new ListGridSource(r.Columns.Select(GridColumn.From).ToList(), r.Rows);
                if (!string.IsNullOrEmpty(QuickFilter)) PageSource.QuickFilter = QuickFilter;
            }
            PageStatus = $"{r.Rows.Count:N0} rows · {DateTime.Now:HH:mm:ss}";
        }
        catch (Exception ex) { PageError = ex.Message; }
    }

    public string? CellOf(int row, string column)
    {
        if (PageSource == null || row < 0 || row >= PageSource.RowCount) return null;
        var i = PageSource.Columns.ToList().FindIndex(c => c.Name == column);
        return i < 0 ? null : PageSource.GetCell(row, i);
    }

    // ------------------------------------------------------------------ actions

    public async Task CancelAsync(int pid, bool terminate)
    {
        if (terminate && !await Dialogs.ConfirmAsync("Terminate session", $"Terminate backend {pid}? Its open transaction is rolled back and the client is disconnected.", "Terminate", danger: true)) return;
        try
        {
            var ok = terminate ? await Admin.TerminateBackendAsync(pid) : await Admin.CancelBackendAsync(pid);
            Dialogs.Notify(ok ? $"{(terminate ? "Terminated" : "Cancelled")} {pid}" : $"Backend {pid} not found", ok ? NotifyLevel.Success : NotifyLevel.Warning);
        }
        catch (Exception ex) { await Dialogs.ErrorAsync("Failed", ex.Message); }
        await RefreshPageAsync();
    }

    [RelayCommand]
    private async Task CreateStatementsExtensionAsync()
    {
        var r = await DbMaster.Core.Ddl.DdlExecutor.ExecuteAsync(Target.Server, Target.Database, "CREATE EXTENSION IF NOT EXISTS pg_stat_statements;");
        if (!r.Success) { await Dialogs.ErrorAsync("pg_stat_statements", r.Error ?? ""); return; }
        Dialogs.Notify("pg_stat_statements created. It also needs shared_preload_libraries = 'pg_stat_statements' and a restart to collect data.", NotifyLevel.Info);
        await RefreshPageAsync();
    }

    [RelayCommand]
    private async Task ResetStatementsAsync()
    {
        if (!await Dialogs.ConfirmAsync("Reset statistics", "Reset pg_stat_statements for the whole server?", "Reset", danger: true)) return;
        await Admin.ResetStatementsAsync();
        await RefreshPageAsync();
    }

    public async Task EditSettingAsync(int row)
    {
        var name = CellOf(row, "name");
        if (name == null) return;
        var settings = await Admin.SettingsAsync();
        var s = settings.FirstOrDefault(x => x.Name == name);
        if (s == null) return;
        var fields = new List<FormField>
        {
            new InfoField("desc", $"{s.Description}\n\nContext: {s.Context} · source: {s.Source} · default: {s.BootValue}{(s.Unit != null ? " · unit: " + s.Unit : "")}{(s.Min != null ? $" · range {s.Min}…{s.Max}" : "")}" +
                (s.Context is "postmaster" ? "\nChanging it requires a server restart." : s.Context is "internal" ? "\nRead-only." : "")),
        };
        if (s.EnumValues != null) fields.Add(new ChoiceField("value", "New value", s.EnumValues, s.Setting));
        else if (s.VarType == "bool") fields.Add(new ChoiceField("value", "New value", new[] { "on", "off" }, s.Setting));
        else fields.Add(new TextField("value", "New value" + (s.Unit != null ? $" (in {s.Unit}, or with a unit like 64MB)" : ""), s.Setting ?? ""));
        fields.Add(new CheckField("reset", "Reset to default (ALTER SYSTEM RESET)", false));
        fields.Add(new CheckField("reload", "Reload configuration now (pg_reload_conf)", true));
        await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Change setting", Subtitle = name, Target = Target, ExecuteText = "Apply",
            Fields = fields,
            BuildSql = v => AdminService.AlterSystemSql(name, v.B("reset") ? null : v.S("value")) + (v.B("reload") ? "\nSELECT pg_reload_conf();" : ""),
            AfterSuccess = async _ => await RefreshPageAsync(),
        });
    }

    public Task MaintenanceAsync(IEnumerable<string> qualifiedTables, string op) => MaintenanceForm.ShowAsync(Main, Target, qualifiedTables.ToList(), op, null);

    // ------------------------------------------------------------------ logs

    private async Task LoadLogFilesAsync()
    {
        try
        {
            var files = await Admin.LogFilesAsync();
            LogFiles.Clear();
            foreach (var f in files) LogFiles.Add(f.Name);
            if (LogFile == null || !LogFiles.Contains(LogFile)) LogFile = LogFiles.FirstOrDefault();
            else await LoadLogAsync();
            PageError = files.Count == 0 ? "No log files. Enable logging_collector to keep server logs in the data directory." : null;
        }
        catch (Exception ex) { PageError = ex.Message + "\nReading logs needs superuser or the pg_read_server_files / pg_monitor roles."; }
    }

    [RelayCommand]
    private async Task LoadLogAsync()
    {
        if (LogFile == null) return;
        try { LogText = await Admin.ReadLogTailAsync(LogFile, 256 * 1024); }
        catch (Exception ex) { LogText = ex.Message; }
    }

    public override async Task OnClosedAsync()
    {
        _closed = true;
        _timer.Stop();
        var session = _session;
        _session = null;
        if (session != null) await session.DisposeAsync();
    }
}
