using Npgsql;

namespace DbMaster.Core.Catalog;

/// <summary>Small helpers for running catalog queries with positional ($1) parameters.</summary>
public static class Db
{
    public static async Task<List<T>> QueryAsync<T>(NpgsqlConnection conn, string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct, params object?[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        AddArgs(cmd, args);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        var list = new List<T>();
        while (await r.ReadAsync(ct).ConfigureAwait(false)) list.Add(map(r));
        return list;
    }

    public static async Task<T?> ScalarAsync<T>(NpgsqlConnection conn, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        AddArgs(cmd, args);
        var v = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        if (v is null or DBNull) return default;
        if (v is T t) return t;
        return (T)Convert.ChangeType(v, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public static async Task<int> ExecAsync(NpgsqlConnection conn, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        AddArgs(cmd, args);
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public static void AddArgs(NpgsqlCommand cmd, object?[] args)
    {
        foreach (var a in args)
        {
            var p = a is uint
                ? new NpgsqlParameter { Value = a, NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Oid }
                : new NpgsqlParameter { Value = a ?? DBNull.Value };
            cmd.Parameters.Add(p);
        }
    }

    public static string? Str(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetValue(i)?.ToString();
    public static string S(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? "" : r.GetValue(i)?.ToString() ?? "";
    public static bool B(this NpgsqlDataReader r, int i) => !r.IsDBNull(i) && r.GetBoolean(i);
    public static uint U(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToUInt32(r.GetValue(i));
    public static long L(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? 0 : Convert.ToInt64(r.GetValue(i));
    public static double? D(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : Convert.ToDouble(r.GetValue(i));
    public static char C(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? ' ' : r.GetChar(i);
    public static string[] Arr(this NpgsqlDataReader r, int i) => r.IsDBNull(i) ? Array.Empty<string>() : r.GetFieldValue<string[]>(i);
}
