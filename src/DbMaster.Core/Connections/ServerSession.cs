using System.Collections.Concurrent;
using Npgsql;
using DbMaster.Core.Storage;

namespace DbMaster.Core.Connections;

/// <summary>
/// An opened server: owns the SSH tunnel (if any) and one pooled data source per database.
/// Every consumer (query tab, explorer, monitor, export) opens its own connection, so a slow
/// query never blocks browsing.
/// </summary>
public sealed class ServerSession : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, NpgsqlDataSource> _sources = new();
    private readonly string? _password;
    private readonly SshTunnel? _tunnel;

    public ConnectionProfile Profile { get; }
    public Version ServerVersion { get; private set; } = new(0, 0);
    public string ServerVersionText { get; private set; } = "";
    public int ServerVersionNum => ServerVersion.Major * 10000 + Math.Max(0, ServerVersion.Minor);
    public string CurrentUser { get; private set; } = "";
    public bool IsSuperuser { get; private set; }

    private ServerSession(ConnectionProfile profile, string? password, SshTunnel? tunnel)
    {
        Profile = profile;
        _password = password;
        _tunnel = tunnel;
    }

    public static async Task<ServerSession> OpenAsync(ConnectionProfile profile, string? password = null, string? sshSecret = null, CancellationToken ct = default)
    {
        password ??= SecretProtector.Unprotect(profile.PasswordProtected);
        SshTunnel? tunnel = null;
        if (profile.Ssh.Enabled)
            tunnel = await SshTunnel.OpenAsync(profile.Ssh, profile.Host, profile.Port, sshSecret, ct).ConfigureAwait(false);

        var s = new ServerSession(profile, password, tunnel);
        try
        {
            await using var conn = await s.OpenConnectionAsync(null, ct).ConfigureAwait(false);
            s.ServerVersion = conn.PostgreSqlVersion;
            await using var cmd = new NpgsqlCommand("select version(), current_user, (select rolsuper from pg_roles where rolname = current_user)", conn);
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                s.ServerVersionText = r.GetString(0);
                s.CurrentUser = r.GetString(1);
                s.IsSuperuser = !r.IsDBNull(2) && r.GetBoolean(2);
            }
            return s;
        }
        catch
        {
            await s.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Host/port actually used (127.0.0.1:tunnel when SSH is on). External tools (pg_dump) connect here.</summary>
    public string EffectiveHost => _tunnel != null ? "127.0.0.1" : Profile.Host;
    public int EffectivePort => _tunnel?.LocalPort ?? Profile.Port;
    internal string? Password => _password;

    /// <summary>Environment for libpq-based tools (pg_dump, pg_restore, psql) so no password appears on a command line.</summary>
    public Dictionary<string, string> LibpqEnvironment()
    {
        var env = new Dictionary<string, string>
        {
            ["PGHOST"] = EffectiveHost, ["PGPORT"] = EffectivePort.ToString(), ["PGUSER"] = Profile.Username,
            ["PGAPPNAME"] = "DbMaster", ["PGCONNECT_TIMEOUT"] = Math.Max(1, Profile.ConnectTimeoutSeconds).ToString(),
            ["PGSSLMODE"] = Profile.SslMode switch
            {
                SslModeOption.Disable => "disable", SslModeOption.Allow => "allow", SslModeOption.Require => "require",
                SslModeOption.VerifyCA => "verify-ca", SslModeOption.VerifyFull => "verify-full", _ => "prefer",
            },
        };
        if (!string.IsNullOrEmpty(_password)) env["PGPASSWORD"] = _password;
        if (!string.IsNullOrWhiteSpace(Profile.RootCertificate)) env["PGSSLROOTCERT"] = Profile.RootCertificate;
        if (!string.IsNullOrWhiteSpace(Profile.ClientCertificate)) env["PGSSLCERT"] = Profile.ClientCertificate;
        if (!string.IsNullOrWhiteSpace(Profile.ClientKey)) env["PGSSLKEY"] = Profile.ClientKey;
        return env;
    }

    public string BuildConnectionString(string? database, bool pooling = true)
    {
        var p = Profile;
        var b = new NpgsqlConnectionStringBuilder
        {
            Host = _tunnel != null ? "127.0.0.1" : p.Host,
            Port = _tunnel?.LocalPort ?? p.Port,
            Database = database ?? p.Database,
            Username = p.Username,
            Password = _password,
            ApplicationName = string.IsNullOrWhiteSpace(p.ApplicationName) ? "DbMaster" : p.ApplicationName,
            Timeout = Math.Clamp(p.ConnectTimeoutSeconds, 1, 1024),
            CommandTimeout = 0, // never time out client-side; statement_timeout is server-side and the user can always cancel
            KeepAlive = 30,
            TcpKeepAlive = true,
            Pooling = pooling,
            MaxPoolSize = 64,
            ConnectionIdleLifetime = 120,
            SslMode = p.SslMode switch
            {
                SslModeOption.Disable => SslMode.Disable,
                SslModeOption.Allow => SslMode.Allow,
                SslModeOption.Require => SslMode.Require,
                SslModeOption.VerifyCA => SslMode.VerifyCA,
                SslModeOption.VerifyFull => SslMode.VerifyFull,
                _ => SslMode.Prefer,
            },
            IncludeErrorDetail = true,
        };
        if (!string.IsNullOrWhiteSpace(p.RootCertificate)) b.RootCertificate = p.RootCertificate;
        if (!string.IsNullOrWhiteSpace(p.ClientCertificate)) b.SslCertificate = p.ClientCertificate;
        if (!string.IsNullOrWhiteSpace(p.ClientKey)) b.SslKey = p.ClientKey;
        if (!string.IsNullOrWhiteSpace(p.SearchPath)) b.SearchPath = p.SearchPath;
        var opts = new List<string>();
        if (p.StatementTimeoutSeconds > 0) opts.Add($"-c statement_timeout={p.StatementTimeoutSeconds * 1000}");
        if (p.ReadOnly) opts.Add("-c default_transaction_read_only=on");
        if (opts.Count > 0) b.Options = string.Join(' ', opts);
        return b.ConnectionString;
    }

    public NpgsqlDataSource GetDataSource(string? database)
    {
        var db = database ?? Profile.Database;
        return _sources.GetOrAdd(db, d => NpgsqlDataSource.Create(BuildConnectionString(d)));
    }

    /// <summary>Closes this app's idle pooled connections to a database (they would block RENAME / SET TABLESPACE).</summary>
    public void ClearPool(string database)
    {
        if (_sources.TryGetValue(database, out var ds)) ds.Clear();
    }

    public async Task<NpgsqlConnection> OpenConnectionAsync(string? database, CancellationToken ct = default)
    {
        var conn = GetDataSource(database).CreateConnection();
        await conn.OpenAsync(ct).ConfigureAwait(false);
        return conn;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var ds in _sources.Values)
        {
            try { await ds.DisposeAsync().ConfigureAwait(false); } catch { /* ignore */ }
        }
        _sources.Clear();
        _tunnel?.Dispose();
    }
}
