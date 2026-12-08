using DbMaster.Core.Connections;
using DbMaster.Core.Storage;
using Npgsql;

namespace DbMaster.Core.Tests;

/// <summary>
/// Integration tests run against a real PostgreSQL. Configure with DBMASTER_TEST_PG
/// (e.g. "host=127.0.0.1 port=5432 user=postgres password=secret"); defaults to localhost trust auth.
/// Each test class gets its own throwaway database.
/// </summary>
public sealed class TestDb : IAsyncLifetime
{
    public ConnectionProfile Profile { get; private set; } = new();
    public string? Password { get; private set; }
    public string Database { get; } = "dbm_test_" + Guid.NewGuid().ToString("N")[..10];
    public bool Available { get; private set; }
    public string Role => Database + "_r";
    public ServerSession Server { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        AppPaths.Override(Path.Combine(Path.GetTempPath(), "dbmaster-tests"));
        var spec = Environment.GetEnvironmentVariable("DBMASTER_TEST_PG") ?? "host=127.0.0.1 port=5432 user=postgres dbname=postgres";
        ConnectionUri.TryParse(spec, out var p, out var pw);
        p.SslMode = SslModeOption.Disable;
        Password = pw;
        Profile = p;
        try
        {
            var admin = await ServerSession.OpenAsync(p, pw);
            await using (var c = await admin.OpenConnectionAsync("postgres"))
            await using (var cmd = new NpgsqlCommand($"CREATE DATABASE {Database}", c))
                await cmd.ExecuteNonQueryAsync();
            await admin.DisposeAsync();
            var tp = p.Clone();
            tp.Database = Database;
            Profile = tp;
            Server = await ServerSession.OpenAsync(tp, pw);
            Available = true;
        }
        catch
        {
            Available = false;
        }
    }

    public void RequireServer()
    {
        if (!Available) Assert.Skip("PostgreSQL not available (set DBMASTER_TEST_PG).");
    }

    public async Task ExecAsync(string sql)
    {
        await using var c = await Server.OpenConnectionAsync(Database);
        foreach (var st in DbMaster.Core.Sql.SqlSplitter.Split(sql))
        {
            await using var cmd = new NpgsqlCommand(st.Text, c);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task<T?> ScalarAsync<T>(string sql)
    {
        await using var c = await Server.OpenConnectionAsync(Database);
        await using var cmd = new NpgsqlCommand(sql, c);
        var v = await cmd.ExecuteScalarAsync();
        return v is DBNull or null ? default : (T)Convert.ChangeType(v, typeof(T));
    }

    public async ValueTask DisposeAsync()
    {
        if (!Available) return;
        await Server.DisposeAsync();
        NpgsqlConnection.ClearAllPools();
        try
        {
            var admin = await ServerSession.OpenAsync(Profile.Clone().Also(x => x.Database = "postgres"), Password);
            await using var c = await admin.OpenConnectionAsync("postgres");
            await using (var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Database} WITH (FORCE)", c))
                await cmd.ExecuteNonQueryAsync();
            await using (var cmd = new NpgsqlCommand($"DROP ROLE IF EXISTS {Role}", c))
                await cmd.ExecuteNonQueryAsync();
            await admin.DisposeAsync();
        }
        catch { /* best effort */ }
    }
}

internal static class Ext
{
    public static T Also<T>(this T t, Action<T> a) { a(t); return t; }
}

public static class TestDbExt
{
    public static void ClearPools() => NpgsqlConnection.ClearAllPools();
}
