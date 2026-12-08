using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Analysis;

public sealed record NotifyMessage(DateTime At, string Channel, string? Payload, int Pid, bool Sent = false);

/// <summary>
/// LISTEN/NOTIFY console backend. Owns one dedicated (non-pooled) connection that waits for notifications in short
/// slices, so LISTEN/UNLISTEN/NOTIFY commands can be interleaved without breaking the wait.
/// </summary>
public sealed class NotifyListener : IAsyncDisposable
{
    private readonly NpgsqlConnection _conn;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private readonly HashSet<string> _channels = new(StringComparer.Ordinal);

    public event Action<NotifyMessage>? Received;
    public event Action<Exception>? Failed;
    public IReadOnlyCollection<string> Channels { get { lock (_channels) return _channels.ToList(); } }
    public int BackendPid => _conn.ProcessID;

    private NotifyListener(NpgsqlConnection conn) => _conn = conn;

    public static async Task<NotifyListener> StartAsync(ServerSession server, string database, CancellationToken ct = default)
    {
        var conn = new NpgsqlConnection(server.BuildConnectionString(database, pooling: false));
        await conn.OpenAsync(ct).ConfigureAwait(false);
        var l = new NotifyListener(conn);
        conn.Notification += (_, e) => l.Received?.Invoke(new NotifyMessage(DateTime.Now, e.Channel, e.Payload, e.PID));
        l._loop = Task.Run(l.LoopAsync);
        return l;
    }

    private async Task LoopAsync()
    {
        var ct = _cts.Token;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await _gate.WaitAsync(ct).ConfigureAwait(false);
                try { await _conn.WaitAsync(150, ct).ConfigureAwait(false); }
                finally { _gate.Release(); }
                await Task.Yield();
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                Failed?.Invoke(ex);
                break;
            }
        }
    }

    private async Task ExecAsync(string sql, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand(sql, _conn);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task ListenAsync(string channel, CancellationToken ct = default)
    {
        await ExecAsync($"LISTEN {Ident.Quote(channel)}", ct);
        lock (_channels) _channels.Add(channel);
    }

    public async Task UnlistenAsync(string channel, CancellationToken ct = default)
    {
        await ExecAsync($"UNLISTEN {Ident.Quote(channel)}", ct);
        lock (_channels) _channels.Remove(channel);
    }

    public async Task<NotifyMessage> NotifyAsync(string channel, string? payload, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = new NpgsqlCommand("select pg_notify($1, $2)", _conn);
            cmd.Parameters.Add(new NpgsqlParameter { Value = channel });
            cmd.Parameters.Add(new NpgsqlParameter { Value = (object?)payload ?? DBNull.Value });
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
        return new NotifyMessage(DateTime.Now, channel, payload, _conn.ProcessID, Sent: true);
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_loop != null) try { await _loop.ConfigureAwait(false); } catch { }
        await _conn.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
        _gate.Dispose();
    }
}
