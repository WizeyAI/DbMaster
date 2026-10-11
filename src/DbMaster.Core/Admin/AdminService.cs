using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Admin;

public sealed record ServerSample
{
    public DateTime At { get; init; } = DateTime.Now;
    public long XactCommit { get; init; }
    public long XactRollback { get; init; }
    public long BlksRead { get; init; }
    public long BlksHit { get; init; }
    public long TupReturned { get; init; }
    public long TupFetched { get; init; }
    public long TupInserted { get; init; }
    public long TupUpdated { get; init; }
    public long TupDeleted { get; init; }
    public long Deadlocks { get; init; }
    public long TempBytes { get; init; }
    public int Active { get; init; }
    public int Idle { get; init; }
    public int IdleInTx { get; init; }
    public int Waiting { get; init; }
    public int Total { get; init; }
    public int MaxConnections { get; init; }
    public double LongestQuerySeconds { get; init; }
    public double LongestTxSeconds { get; init; }
    public long TotalSizeBytes { get; init; }
    public DateTime StartedAt { get; init; }
    public bool InRecovery { get; init; }
    public long WalBytes { get; init; }
    public int Locks { get; init; }
    public int BlockedSessions { get; init; }
}

public sealed record ActivityRow(int Pid, string? Database, string? User, string? Application, string? Client, string? BackendType, string? State,
    string? WaitEventType, string? WaitEvent, DateTime? XactStart, DateTime? QueryStart, double? DurationSeconds, string? Query, int[] BlockedBy);

public sealed record LockRow(int Pid, string LockType, string? Relation, string Mode, bool Granted, int[] BlockedBy, string? Query, double? WaitSeconds, string? User);

public sealed record SettingRow(string Name, string? Setting, string? Unit, string Category, string? Description, string Context, string VarType, string Source,
    string? Min, string? Max, string[]? EnumValues, string? BootValue, string? ResetValue, bool PendingRestart);

public sealed class MaintenanceOptions
{
    /// <summary>VACUUM, ANALYZE, REINDEX, CLUSTER.</summary>
    public string Operation { get; set; } = "VACUUM";
    public bool Full { get; set; }
    public bool Freeze { get; set; }
    public bool Analyze { get; set; } = true;
    public bool Verbose { get; set; } = true;
    public bool SkipLocked { get; set; }
    public bool Concurrently { get; set; }
    public bool DisablePageSkipping { get; set; }
}

/// <summary>Monitoring and administration queries. All read-only except the explicit actions (cancel, terminate, ALTER SYSTEM, maintenance).</summary>
public sealed class AdminService
{
    private readonly ServerSession _s;
    private readonly string _db;
    public AdminService(ServerSession server, string database) { _s = server; _db = database; }
    private int V => _s.ServerVersionNum;

    private async Task<T> Conn<T>(Func<NpgsqlConnection, Task<T>> f, CancellationToken ct)
    {
        await using var c = await _s.OpenConnectionAsync(_db, ct);
        return await f(c);
    }

    private Task<List<T>> Q<T>(string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args) => Conn(c => Db.QueryAsync(c, sql, map, ct, args), ct);

    // ------------------------------------------------------------------ dashboard

    public Task<ServerSample> SampleAsync(CancellationToken ct = default) => Conn(async c =>
    {
        var walExpr = "pg_wal_lsn_diff(case when pg_is_in_recovery() then pg_last_wal_replay_lsn() else pg_current_wal_lsn() end, '0/0')::bigint";
        var rows = await Db.QueryAsync(c, $@"
select coalesce(sum(xact_commit),0)::bigint, coalesce(sum(xact_rollback),0)::bigint, coalesce(sum(blks_read),0)::bigint, coalesce(sum(blks_hit),0)::bigint,
       coalesce(sum(tup_returned),0)::bigint, coalesce(sum(tup_fetched),0)::bigint, coalesce(sum(tup_inserted),0)::bigint, coalesce(sum(tup_updated),0)::bigint,
       coalesce(sum(tup_deleted),0)::bigint, coalesce(sum(deadlocks),0)::bigint, coalesce(sum(temp_bytes),0)::bigint,
       (select count(*) from pg_stat_activity where state = 'active' and backend_type = 'client backend')::int,
       (select count(*) from pg_stat_activity where state = 'idle' and backend_type = 'client backend')::int,
       (select count(*) from pg_stat_activity where state like 'idle in transaction%' and backend_type = 'client backend')::int,
       (select count(*) from pg_stat_activity where wait_event_type = 'Lock')::int,
       (select count(*) from pg_stat_activity where backend_type = 'client backend')::int,
       current_setting('max_connections')::int,
       coalesce((select extract(epoch from max(now() - query_start)) from pg_stat_activity where state = 'active' and backend_type = 'client backend' and pid <> pg_backend_pid()), 0)::float8,
       coalesce((select extract(epoch from max(now() - xact_start)) from pg_stat_activity where xact_start is not null and backend_type = 'client backend' and pid <> pg_backend_pid()), 0)::float8,
       (select coalesce(sum(pg_database_size(oid)), 0) from pg_database where datallowconn)::bigint,
       pg_postmaster_start_time(), pg_is_in_recovery(), {walExpr},
       (select count(*) from pg_locks)::int,
       (select count(*) from pg_stat_activity where cardinality(pg_blocking_pids(pid)) > 0)::int
from pg_stat_database", r => new ServerSample
        {
            XactCommit = r.L(0), XactRollback = r.L(1), BlksRead = r.L(2), BlksHit = r.L(3), TupReturned = r.L(4), TupFetched = r.L(5),
            TupInserted = r.L(6), TupUpdated = r.L(7), TupDeleted = r.L(8), Deadlocks = r.L(9), TempBytes = r.L(10),
            Active = r.GetInt32(11), Idle = r.GetInt32(12), IdleInTx = r.GetInt32(13), Waiting = r.GetInt32(14), Total = r.GetInt32(15), MaxConnections = r.GetInt32(16),
            LongestQuerySeconds = r.GetDouble(17), LongestTxSeconds = r.GetDouble(18), TotalSizeBytes = r.L(19), StartedAt = r.GetDateTime(20), InRecovery = r.B(21),
            WalBytes = r.L(22), Locks = r.GetInt32(23), BlockedSessions = r.GetInt32(24),
        }, ct);
        return rows[0];
    }, ct);

    public Task<List<(string Name, long Size, long Connections, long Commits, double HitRatio)>> DatabasesAsync(CancellationToken ct = default) => Q(@"
select d.datname, pg_database_size(d.oid), coalesce(s.numbackends, 0), coalesce(s.xact_commit, 0),
       coalesce(round(100.0 * s.blks_hit / nullif(s.blks_hit + s.blks_read, 0), 2), 100)::float8
from pg_database d left join pg_stat_database s on s.datid = d.oid where d.datallowconn order by 2 desc",
        r => (r.S(0), r.L(1), r.L(2), r.L(3), r.GetDouble(4)), ct);

    // ------------------------------------------------------------------ activity & locks

    public Task<List<ActivityRow>> ActivityAsync(bool includeIdle, bool includeSystem, CancellationToken ct = default) => Q($@"
select a.pid, a.datname, a.usename, a.application_name, coalesce(host(a.client_addr), case when a.client_port = -1 then 'local' end), a.backend_type, a.state,
       a.wait_event_type, a.wait_event, a.xact_start, a.query_start,
       extract(epoch from now() - coalesce(a.query_start, a.backend_start))::float8, a.query, pg_blocking_pids(a.pid)
from pg_stat_activity a
where a.pid <> pg_backend_pid()
  {(includeIdle ? "" : "and coalesce(a.state, '') not in ('idle')")}
  {(includeSystem ? "" : "and a.backend_type = 'client backend'")}
order by a.state = 'active' desc, a.query_start nulls last",
        r => new ActivityRow(r.GetInt32(0), r.Str(1), r.Str(2), r.Str(3), r.Str(4), r.Str(5), r.Str(6), r.Str(7), r.Str(8),
            r.IsDBNull(9) ? null : r.GetDateTime(9), r.IsDBNull(10) ? null : r.GetDateTime(10), r.D(11), r.Str(12),
            r.IsDBNull(13) ? Array.Empty<int>() : r.GetFieldValue<int[]>(13)), ct);

    public Task<List<LockRow>> LocksAsync(CancellationToken ct = default) => Q(@"
select l.pid, l.locktype, case when l.relation is not null then l.relation::regclass::text end, l.mode, l.granted, pg_blocking_pids(l.pid), a.query,
       case when not l.granted then extract(epoch from now() - a.state_change)::float8 end, a.usename
from pg_locks l left join pg_stat_activity a on a.pid = l.pid
where l.pid <> pg_backend_pid() and (l.locktype <> 'virtualxid' or not l.granted)
order by l.granted, l.pid",
        r => new LockRow(r.GetInt32(0), r.S(1), r.Str(2), r.S(3), r.B(4), r.IsDBNull(5) ? Array.Empty<int>() : r.GetFieldValue<int[]>(5), r.Str(6), r.D(7), r.Str(8)), ct);

    public Task<bool> CancelBackendAsync(int pid, CancellationToken ct = default) => Conn(c => Db.ScalarAsync<bool>(c, "select pg_cancel_backend($1)", ct, pid), ct);
    public Task<bool> TerminateBackendAsync(int pid, CancellationToken ct = default) => Conn(c => Db.ScalarAsync<bool>(c, "select pg_terminate_backend($1)", ct, pid), ct);

    // ------------------------------------------------------------------ statements

    public Task<bool> HasPgStatStatementsAsync(CancellationToken ct = default) =>
        Conn(c => Db.ScalarAsync<bool>(c, "select exists(select 1 from pg_extension where extname = 'pg_stat_statements')", ct), ct);

    public string StatementsSql(string orderBy, int limit)
    {
        var total = V >= 130000 ? "total_exec_time" : "total_time";
        var mean = V >= 130000 ? "mean_exec_time" : "mean_time";
        var order = orderBy switch { "calls" => "calls", "mean" => mean, "rows" => "rows", "io" => "shared_blks_read", _ => total };
        return $@"select round({total}::numeric, 1) as total_ms, calls, round({mean}::numeric, 2) as mean_ms, rows,
       round(100.0 * shared_blks_hit / nullif(shared_blks_hit + shared_blks_read, 0), 1) as hit_pct,
       shared_blks_read, temp_blks_written, pg_get_userbyid(userid) as role, (select datname from pg_database where oid = dbid) as database, query
from pg_stat_statements order by {order} desc limit {limit}";
    }

    public Task ResetStatementsAsync(CancellationToken ct = default) => Conn(async c => { await Db.ExecAsync(c, "select pg_stat_statements_reset()", ct); return true; }, ct);

    // ------------------------------------------------------------------ tables & indexes health

    public const string TableHealthSql = @"
select s.schemaname as schema, s.relname as table,
       pg_size_pretty(pg_total_relation_size(s.relid)) as total_size, pg_total_relation_size(s.relid) as total_bytes,
       s.n_live_tup as live_rows, s.n_dead_tup as dead_rows,
       round(100.0 * s.n_dead_tup / nullif(s.n_live_tup + s.n_dead_tup, 0), 1) as dead_pct,
       s.seq_scan, s.idx_scan, s.n_tup_ins as inserts, s.n_tup_upd as updates, s.n_tup_del as deletes,
       greatest(s.last_vacuum, s.last_autovacuum) as last_vacuum, greatest(s.last_analyze, s.last_autoanalyze) as last_analyze,
       age(c.relfrozenxid) as xid_age
from pg_stat_user_tables s join pg_class c on c.oid = s.relid
order by pg_total_relation_size(s.relid) desc";

    public const string IndexHealthSql = @"
with idx as (
  select s.schemaname, s.relname as table, s.indexrelname as index, s.idx_scan, pg_relation_size(s.indexrelid) as bytes,
         i.indisunique, i.indisprimary, i.indisvalid, i.indrelid, i.indkey::text as key, coalesce(i.indexprs::text, '') as exprs, coalesce(i.indpred::text, '') as pred, i.indclass::text as cls
  from pg_stat_user_indexes s join pg_index i on i.indexrelid = s.indexrelid
)
select * from (
select schemaname as schema, ""table"", index, pg_size_pretty(bytes) as size, bytes, idx_scan as scans,
       case when not indisvalid then 'INVALID'
            when exists (select 1 from idx d where d.indrelid = idx.indrelid and d.key = idx.key and d.exprs = idx.exprs and d.pred = idx.pred and d.cls = idx.cls and d.index < idx.index) then 'duplicate'
            when idx_scan = 0 and not indisunique and not indisprimary then 'unused'
            else '' end as issue
from idx) x order by issue = '', bytes desc";

    // ------------------------------------------------------------------ maintenance

    public static string MaintenanceSql(MaintenanceOptions o, string? target, int serverVersionNum = 140000)
    {
        var opts = new List<string>();
        switch (o.Operation)
        {
            case "VACUUM":
                if (o.Full) opts.Add("FULL");
                if (o.Freeze) opts.Add("FREEZE");
                if (o.Analyze) opts.Add("ANALYZE");
                if (o.Verbose) opts.Add("VERBOSE");
                if (o.SkipLocked) opts.Add("SKIP_LOCKED");
                if (o.DisablePageSkipping) opts.Add("DISABLE_PAGE_SKIPPING");
                return $"VACUUM{(opts.Count > 0 ? " (" + string.Join(", ", opts) + ")" : "")}{(target != null ? " " + target : "")};";
            case "ANALYZE":
                if (o.Verbose) opts.Add("VERBOSE");
                if (o.SkipLocked) opts.Add("SKIP_LOCKED");
                return $"ANALYZE{(opts.Count > 0 ? " (" + string.Join(", ", opts) + ")" : "")}{(target != null ? " " + target : "")};";
            case "REINDEX":
                if (o.Verbose) opts.Add("VERBOSE");
                if (o.Concurrently && serverVersionNum >= 140000) opts.Add("CONCURRENTLY");
                else if (o.Concurrently && target != null)
                {
                    // before 14 the keyword goes after the object kind: REINDEX TABLE CONCURRENTLY x
                    var sp = target.IndexOf(' ');
                    target = sp > 0 ? target[..sp] + " CONCURRENTLY" + target[sp..] : target;
                }
                return $"REINDEX{(opts.Count > 0 ? " (" + string.Join(", ", opts) + ")" : "")} {target};";
            case "CLUSTER":
                return $"CLUSTER{(o.Verbose ? " (VERBOSE)" : "")}{(target != null ? " " + target : "")};";
        }
        throw new ArgumentException(o.Operation);
    }

    /// <summary>Live progress of running VACUUM / CREATE INDEX / CLUSTER / ANALYZE / basebackup / COPY commands.</summary>
    public Task<List<(int Pid, string Command, string? Relation, string Phase, double? Percent)>> ProgressAsync(CancellationToken ct = default)
    {
        var parts = new List<string>
        {
            "select pid, 'VACUUM', relid::regclass::text, phase, round(100.0 * heap_blks_scanned / nullif(heap_blks_total, 0), 1)::float8 from pg_stat_progress_vacuum",
            "select pid, command, relid::regclass::text, phase, round(100.0 * blocks_done / nullif(blocks_total, 0), 1)::float8 from pg_stat_progress_create_index",
            "select pid, command, relid::regclass::text, phase, round(100.0 * heap_blks_scanned / nullif(heap_blks_total, 0), 1)::float8 from pg_stat_progress_cluster",
        };
        if (V >= 130000) parts.Add("select pid, 'ANALYZE', relid::regclass::text, phase, round(100.0 * sample_blks_scanned / nullif(sample_blks_total, 0), 1)::float8 from pg_stat_progress_analyze");
        if (V >= 140000) parts.Add("select pid, 'COPY ' || command, relid::regclass::text, type, round(100.0 * bytes_processed / nullif(bytes_total, 0), 1)::float8 from pg_stat_progress_copy");
        return Q(string.Join("\nunion all\n", parts), r => (r.GetInt32(0), r.S(1), r.Str(2), r.S(3), r.D(4)), ct);
    }

    // ------------------------------------------------------------------ configuration

    public Task<List<SettingRow>> SettingsAsync(CancellationToken ct = default) => Q(@"
select name, setting, unit, category, short_desc, context, vartype, source, min_val, max_val, enumvals, boot_val, reset_val, pending_restart
from pg_settings order by category, name",
        r => new SettingRow(r.S(0), r.Str(1), r.Str(2), r.S(3), r.Str(4), r.S(5), r.S(6), r.S(7), r.Str(8), r.Str(9),
            r.IsDBNull(10) ? null : r.GetFieldValue<string[]>(10), r.Str(11), r.Str(12), r.B(13)), ct);

    public static string AlterSystemSql(string name, string? value) =>
        value == null ? $"ALTER SYSTEM RESET {Ident.Quote(name)};" : $"ALTER SYSTEM SET {Ident.Quote(name)} = {Ident.Literal(value)};";

    public Task<bool> ReloadConfigAsync(CancellationToken ct = default) => Conn(c => Db.ScalarAsync<bool>(c, "select pg_reload_conf()", ct), ct);

    public const string HbaSql = "select line_number, type, database, user_name, address, netmask, auth_method, options, error from pg_hba_file_rules order by line_number";

    // ------------------------------------------------------------------ roles & privileges

    /// <summary>One row per table in a schema with the role's effective privileges (inherited ones included).</summary>
    public string PrivilegeMatrixSql(string role, string schema) => $@"
select c.relname as object,
       case c.relkind when 'r' then 'table' when 'p' then 'table' when 'v' then 'view' when 'm' then 'matview' when 'S' then 'sequence' when 'f' then 'foreign' end as kind,
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'SELECT') then '✓' else '' end) end as ""SELECT"",
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'INSERT') then '✓' else '' end) end as ""INSERT"",
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'UPDATE') then '✓' else '' end) end as ""UPDATE"",
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'DELETE') then '✓' else '' end) end as ""DELETE"",
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'TRUNCATE') then '✓' else '' end) end as ""TRUNCATE"",
       case when c.relkind = 'S' then '' else (case when has_table_privilege({Ident.Literal(role)}, c.oid, 'REFERENCES') then '✓' else '' end) end as ""REFERENCES"",
       case when c.relkind = 'S' then (case when has_sequence_privilege({Ident.Literal(role)}, c.oid, 'USAGE') then '✓' else '' end) else '' end as ""USAGE (seq)"",
       pg_get_userbyid(c.relowner) as owner
from pg_class c join pg_namespace n on n.oid = c.relnamespace
where n.nspname = {Ident.Literal(schema)} and c.relkind in ('r','p','v','m','S','f') and not c.relispartition
order by kind, object";

    public const string RolesOverviewSql = @"
select r.rolname as role, r.rolcanlogin as login, r.rolsuper as superuser, r.rolcreatedb as createdb, r.rolcreaterole as createrole,
       r.rolreplication as replication, r.rolbypassrls as bypassrls, r.rolconnlimit as conn_limit, r.rolvaliduntil as valid_until,
       (select string_agg(g.rolname, ', ' order by g.rolname) from pg_auth_members m join pg_roles g on g.oid = m.roleid where m.member = r.oid) as member_of,
       (select count(*) from pg_stat_activity a where a.usename = r.rolname) as sessions
from pg_roles r where r.rolname !~ '^pg_' order by r.rolcanlogin desc, r.rolname";

    // ------------------------------------------------------------------ replication & logs

    public const string ReplicationSql = @"
select application_name, client_addr, state, sync_state, sent_lsn, write_lsn, flush_lsn, replay_lsn,
       pg_size_pretty(pg_wal_lsn_diff(pg_current_wal_lsn(), replay_lsn)) as replay_lag_bytes, write_lag, flush_lag, replay_lag, backend_start
from pg_stat_replication";

    public const string SlotsSql = @"
select slot_name, plugin, slot_type, database, active, temporary,
       pg_size_pretty(pg_wal_lsn_diff(case when pg_is_in_recovery() then pg_last_wal_receive_lsn() else pg_current_wal_lsn() end, restart_lsn)) as retained_wal, restart_lsn, confirmed_flush_lsn
from pg_replication_slots";

    public Task<List<(string Name, long Size, DateTime Modified)>> LogFilesAsync(CancellationToken ct = default) =>
        Q("select name, size, modification from pg_ls_logdir() order by modification desc", r => (r.S(0), r.L(1), r.GetDateTime(2)), ct);

    public Task<string> ReadLogTailAsync(string file, long maxBytes, CancellationToken ct = default) => Conn(async c =>
    {
        var size = await Db.ScalarAsync<long>(c, "select size from pg_ls_logdir() where name = $1", ct, file);
        var offset = Math.Max(0, size - maxBytes);
        var dir = await Db.ScalarAsync<string>(c, "select current_setting('log_directory')", ct) ?? "log";
        return await Db.ScalarAsync<string>(c, "select pg_read_file($1, $2, $3)", ct, dir + "/" + file, offset, size - offset) ?? "";
    }, ct);

    public const string ServerInfoSql = @"
select 'Version' as property, version() as value
union all select 'Started', pg_postmaster_start_time()::text
union all select 'Uptime', date_trunc('second', now() - pg_postmaster_start_time())::text
union all select 'In recovery (standby)', pg_is_in_recovery()::text
union all select 'Data directory', current_setting('data_directory', true)
union all select 'Config file', current_setting('config_file', true)
union all select 'HBA file', current_setting('hba_file', true)
union all select 'Listen addresses', current_setting('listen_addresses')
union all select 'Port', current_setting('port')
union all select 'Max connections', current_setting('max_connections')
union all select 'Shared buffers', current_setting('shared_buffers')
union all select 'Effective cache size', current_setting('effective_cache_size')
union all select 'Work mem', current_setting('work_mem')
union all select 'Maintenance work mem', current_setting('maintenance_work_mem')
union all select 'WAL level', current_setting('wal_level')
union all select 'Max WAL size', current_setting('max_wal_size')
union all select 'Logging collector', current_setting('logging_collector')
union all select 'Timezone', current_setting('TimeZone')
union all select 'Server encoding', current_setting('server_encoding')
union all select 'Shared preload libraries', current_setting('shared_preload_libraries')";
}
