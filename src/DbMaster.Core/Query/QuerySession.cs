using System.Diagnostics;
using Npgsql;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Query;

/// <summary>
/// A dedicated connection for one editor tab. Executes scripts statement by statement, streams rows in
/// batches, maps server error positions back to the editor and tracks transaction state.
/// Cancellation sends a PostgreSQL cancel request on a separate socket, so it works while the connection is busy.
/// </summary>
public sealed class QuerySession : IAsyncDisposable
{
    private readonly ServerSession _server;
    private NpgsqlConnection? _conn;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IQuerySink? _activeSink;

    public string Database { get; private set; }
    public bool AutoCommit { get; set; } = true;
    public TxState TxState { get; private set; } = TxState.Idle;
    public bool IsBusy { get; private set; }
    public int? BackendPid => _conn?.ProcessID;
    public ServerSession Server => _server;

    public event Action? StateChanged;
    public event Action<string, string, int>? Notification; // channel, payload, pid

    public QuerySession(ServerSession server, string? database = null)
    {
        _server = server;
        Database = database ?? server.Profile.Database;
        _server.ReleaseRequested += OnReleaseRequested;
    }

    /// <summary>
    /// Another part of the app is about to rename or drop this session's database: close the connection if it is
    /// idle and outside a transaction (the next execution reconnects). A busy tab or an open transaction is left alone.
    /// </summary>
    private void OnReleaseRequested(string database)
    {
        if (database != Database || _conn == null || TxState != TxState.Idle) return;
        if (!_gate.Wait(0)) return; // running something (possibly the statement that asked for the release)
        try
        {
            if (_conn == null || TxState != TxState.Idle) return;
            _conn.Notice -= OnNotice;
            _conn.Notification -= OnNotification;
            try { _conn.Dispose(); } catch { }
            _conn = null;
        }
        finally { _gate.Release(); }
        StateChanged?.Invoke();
    }

    public async Task<NpgsqlConnection> EnsureConnectedAsync(CancellationToken ct = default)
    {
        if (_conn is { State: System.Data.ConnectionState.Open }) return _conn;
        if (_conn != null) { try { await _conn.DisposeAsync(); } catch { } }
        _conn = await _server.OpenConnectionAsync(Database, ct).ConfigureAwait(false);
        _conn.Notice += OnNotice;
        _conn.Notification += OnNotification;
        TxState = TxState.Idle;
        StateChanged?.Invoke();
        return _conn;
    }

    public async Task ChangeDatabaseAsync(string database)
    {
        if (database == Database && _conn != null) return;
        if (TxState != TxState.Idle) throw new InvalidOperationException("Commit or roll back the open transaction before switching database.");
        Database = database;
        if (_conn != null)
        {
            _conn.Notice -= OnNotice;
            _conn.Notification -= OnNotification;
            await _conn.DisposeAsync();
            _conn = null;
        }
        StateChanged?.Invoke();
    }

    private void OnNotice(object? sender, NpgsqlNoticeEventArgs e)
    {
        var n = e.Notice;
        var level = n.Severity is "WARNING" ? MessageLevel.Warning : MessageLevel.Notice;
        _activeSink?.Message(new QueryMessage(level, $"{n.Severity}: {n.MessageText}", n.Detail, n.Hint, null, n.SqlState, n.Where));
    }

    private void OnNotification(object? sender, NpgsqlNotificationEventArgs e) =>
        Notification?.Invoke(e.Channel, e.Payload, e.PID);

    public async Task<ExecutionSummary> ExecuteAsync(string script, IQuerySink sink, ExecOptions? options = null, CancellationToken ct = default)
    {
        options ??= new ExecOptions();
        var summary = new ExecutionSummary();
        var total = Stopwatch.StartNew();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        IsBusy = true;
        _activeSink = sink;
        StateChanged?.Invoke();
        try
        {
            var conn = await EnsureConnectedAsync(ct).ConfigureAwait(false);
            var statements = SqlSplitter.Split(script);
            if (statements.Count == 0)
            {
                sink.Message(new QueryMessage(MessageLevel.Info, "Nothing to execute."));
                return summary;
            }
            int resultIndex = 0;
            foreach (var st in statements)
            {
                ct.ThrowIfCancellationRequested();
                var info = StatementClassifier.Classify(st.Text);

                if (!AutoCommit && TxState == TxState.Idle && info.Kind != StatementKind.Transaction && !StatementClassifier.CannotRunInTransaction(st.Text))
                {
                    await using (var begin = new NpgsqlCommand("BEGIN", conn))
                        await begin.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    SetTx(TxState.InTransaction);
                }

                var ok = await RunStatementAsync(conn, st, info, resultIndex++, sink, options, summary, ct).ConfigureAwait(false);
                summary.StatementsRun++;
                if (!ok)
                {
                    summary.Errors++;
                    if (options.StopOnError) break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            summary.Cancelled = true;
            sink.Message(new QueryMessage(MessageLevel.Warning, "Execution cancelled."));
        }
        catch (Exception ex) when (ex is NpgsqlException or System.Net.Sockets.SocketException or IOException or TimeoutException)
        {
            summary.Errors++;
            sink.Message(new QueryMessage(MessageLevel.Error, "Connection error: " + ex.Message));
            await ResetBrokenConnectionAsync();
        }
        finally
        {
            total.Stop();
            summary.Elapsed = total.Elapsed;
            IsBusy = false;
            _activeSink = null;
            _gate.Release();
            StateChanged?.Invoke();
        }
        return summary;
    }

    private async Task<bool> RunStatementAsync(NpgsqlConnection conn, SqlStatement st, StatementInfo info, int index,
        IQuerySink sink, ExecOptions options, ExecutionSummary summary, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var result = new QueryResult { Index = index, Statement = st.Text, StatementOffset = options.ScriptOffset + st.Start };
        // RENAME / DROP / SET TABLESPACE / TEMPLATE of a database fail while anyone else is connected to it,
        // and this app usually is (pooled connections, other tabs): let go of those first
        var exclusiveDb = StatementClassifier.ExclusiveDatabase(st.Text);
        if (exclusiveDb != null && exclusiveDb != Database) _server.ReleaseDatabase(exclusiveDb);
        try
        {
            await using var cmd = new NpgsqlCommand(st.Text, conn) { AllResultTypesAreUnknown = true, CommandTimeout = 0 };
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            bool any = false;
            do
            {
                if (reader.FieldCount > 0)
                {
                    if (any)
                    {
                        // Rare: one statement returning several result sets (e.g. a procedure with refcursors).
                        result = new QueryResult { Index = index, Statement = st.Text, StatementOffset = result.StatementOffset };
                    }
                    any = true;
                    await ReadResultAsync(reader, cmd, result, sink, options, ct).ConfigureAwait(false);
                    summary.TotalRows += result.RowCount;
                }
            } while (await reader.NextResultAsync(ct).ConfigureAwait(false));

            await reader.DisposeAsync();
            sw.Stop();
#pragma warning disable CS0618
            var bc = cmd.Statements.Count > 0 ? cmd.Statements[0] : null;
#pragma warning restore CS0618
            result.RecordsAffected = bc != null ? (long)bc.Rows : reader.RecordsAffected;
            result.CommandTag = bc?.StatementType.ToString();
            result.Elapsed = sw.Elapsed;

            if (!any)
            {
                var affected = info.Kind == StatementKind.Dml && result.RecordsAffected >= 0 ? $" {result.RecordsAffected:N0} row(s) affected." : "";
                sink.Message(new QueryMessage(MessageLevel.Success, $"{info.Verb} completed in {Fmt(sw.Elapsed)}.{affected}"));
            }
            else
            {
                sink.ResultCompleted(result);
                sink.Message(new QueryMessage(MessageLevel.Success, $"{result.RowCount:N0} row(s) fetched in {Fmt(sw.Elapsed)}{(result.Truncated ? $" (limited to {options.MaxRows:N0})" : "")}."));
            }

            switch (info.Tx)
            {
                case TxEffect.Begin: SetTx(TxState.InTransaction); break;
                case TxEffect.Commit:
                case TxEffect.Rollback: SetTx(TxState.Idle); break;
            }
            return true;
        }
        catch (PostgresException pe)
        {
            sw.Stop();
            if (pe.SqlState == "57014" && ct.IsCancellationRequested)
            {
                if (TxState == TxState.InTransaction) SetTx(TxState.Failed);
                throw new OperationCanceledException(ct);
            }
            int? pos = pe.Position > 0 ? options.ScriptOffset + st.Start + pe.Position - 1 : null;
            var detail = pe.Detail;
            if (pe.SqlState == PostgresErrorCodes.ObjectInUse && exclusiveDb != null)
                detail = (detail ?? "") + await _server.ExplainDatabaseInUseAsync(Database, exclusiveDb, CancellationToken.None).ConfigureAwait(false);
            var hint = pe.Hint;
            if (exclusiveDb != null && exclusiveDb == Database && hint == null)
                hint = $"This tab is connected to \"{Database}\" itself. Switch the tab to another database (for example postgres) and run it again.";
            sink.Message(new QueryMessage(MessageLevel.Error, $"ERROR: {pe.MessageText}", detail, hint, pos, pe.SqlState, pe.Where));
            if (TxState == TxState.InTransaction) SetTx(TxState.Failed);
            if (info.Tx is TxEffect.Commit or TxEffect.Rollback) SetTx(TxState.Idle);
            return false;
        }
        catch (OperationCanceledException)
        {
            if (TxState == TxState.InTransaction) SetTx(TxState.Failed);
            throw;
        }
        catch (NpgsqlException ne) when (ne.InnerException is OperationCanceledException || ct.IsCancellationRequested)
        {
            if (TxState == TxState.InTransaction) SetTx(TxState.Failed);
            throw new OperationCanceledException(ct);
        }
    }

    private async Task ReadResultAsync(NpgsqlDataReader reader, NpgsqlCommand cmd, QueryResult result, IQuerySink sink, ExecOptions options, CancellationToken ct)
    {
        var schema = await reader.GetColumnSchemaAsync(ct).ConfigureAwait(false);
        for (int i = 0; i < reader.FieldCount; i++)
        {
            var c = (Npgsql.Schema.NpgsqlDbColumn)schema[i];
            result.Columns.Add(new ResultColumn
            {
                Index = i,
                Name = reader.GetName(i),
                TypeName = c.DataTypeName ?? reader.GetDataTypeName(i),
                TypeOid = reader.GetDataTypeOID(i),
                TableOid = c.TableOID,
                ColumnAttnum = c.ColumnAttributeNumber,
            });
        }
        sink.ResultStarted(result);

        int n = reader.FieldCount;
        var batch = new List<string?[]>(512);
        var flush = Stopwatch.StartNew();
        int count = 0;
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var row = new string?[n];
            for (int i = 0; i < n; i++)
            {
                if (reader.IsDBNull(i)) continue;
                var s = reader.GetString(i);
                if (s.Length > options.MaxCellChars) s = s[..options.MaxCellChars];
                row[i] = s;
            }
            batch.Add(row);
            count++;
            if (batch.Count >= 2000 || (flush.ElapsedMilliseconds > 60 && batch.Count > 0))
            {
                sink.RowsArrived(result, batch);
                batch = new List<string?[]>(2048);
                flush.Restart();
            }
            if (options.MaxRows > 0 && count >= options.MaxRows)
            {
                result.Truncated = true;
                break;
            }
        }
        if (batch.Count > 0) sink.RowsArrived(result, batch);
        result.RowCount = count;

        if (result.Truncated)
        {
            // Stop the server from sending the rest. Outside a transaction we cancel the query (cheap);
            // inside one, cancelling would abort the transaction, so the remaining rows are drained instead.
            if (TxState == TxState.Idle)
            {
                try { cmd.Cancel(); } catch { /* ignore */ }
                try { while (await reader.ReadAsync(CancellationToken.None).ConfigureAwait(false)) { } } catch (PostgresException) { }
            }
        }
    }

    public async Task CommitAsync() => await TxCommandAsync("COMMIT");
    public async Task RollbackAsync() => await TxCommandAsync("ROLLBACK");

    private async Task TxCommandAsync(string sql)
    {
        if (_conn == null) return;
        await _gate.WaitAsync();
        try
        {
            await using var cmd = new NpgsqlCommand(sql, _conn);
            await cmd.ExecuteNonQueryAsync();
            SetTx(TxState.Idle);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Runs a statement on this tab's connection outside of the script runner (e.g. EXPLAIN).</summary>
    public async Task<CollectingSink> RunInternalAsync(string sql, CancellationToken ct = default)
    {
        var sink = new CollectingSink();
        await ExecuteAsync(sql, sink, new ExecOptions { MaxRows = 0 }, ct);
        return sink;
    }

    private void SetTx(TxState s)
    {
        if (TxState == s) return;
        TxState = s;
        StateChanged?.Invoke();
    }

    private async Task ResetBrokenConnectionAsync()
    {
        if (_conn == null) return;
        try { await _conn.DisposeAsync(); } catch { }
        _conn = null;
        TxState = TxState.Idle;
    }

    public static string Fmt(TimeSpan t) =>
        t.TotalMilliseconds < 1 ? "<1 ms" :
        t.TotalSeconds < 1 ? $"{t.TotalMilliseconds:0} ms" :
        t.TotalMinutes < 1 ? $"{t.TotalSeconds:0.00} s" : $"{(int)t.TotalMinutes}m {t.Seconds}s";

    public async ValueTask DisposeAsync()
    {
        _server.ReleaseRequested -= OnReleaseRequested;
        if (_conn != null)
        {
            _conn.Notice -= OnNotice;
            _conn.Notification -= OnNotification;
            try { await _conn.DisposeAsync(); } catch { }
            _conn = null;
        }
    }
}
