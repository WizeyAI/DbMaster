using System.Text;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Analysis;

public sealed record DataTableRef(ServerSession Server, string Database, string Schema, string Table)
{
    public string Qualified => Ident.Qualified(Schema, Table);
    public string Display => $"{Database}.{Schema}.{Table}";
}

public sealed record DataDiffRow(DiffStatus Status, string?[] Key, string?[]? Source, string?[]? Target, HashSet<int> Changed);

public sealed class DataCompareResult
{
    public DataTableRef Source { get; init; } = null!;
    public DataTableRef Target { get; init; } = null!;
    public List<string> Columns { get; init; } = new();
    public List<string> KeyColumns { get; init; } = new();
    public long Identical { get; set; }
    public List<string?[]> OnlyInSource { get; } = new();
    public List<string?[]> OnlyInTarget { get; } = new();
    public List<string?[]> Different { get; } = new();
    /// <summary>Preview rows with their values (capped; the key lists above are complete).</summary>
    public List<DataDiffRow> Rows { get; } = new();
    public TimeSpan Elapsed { get; set; }
    public long Total => Identical + OnlyInSource.Count + OnlyInTarget.Count + Different.Count;
}

public sealed record DataSyncOptions(bool Insert = true, bool Update = true, bool Delete = true);

/// <summary>
/// Compares the rows of two tables (possibly on different servers) by key. Rows are hashed server-side
/// (md5 of the common columns), so only keys and hashes cross the wire until differing rows are fetched.
/// </summary>
public static class DataCompare
{
    private const int Batch = 500;

    public static async Task<DataCompareResult> CompareAsync(DataTableRef source, DataTableRef target, IReadOnlyList<string>? keyColumns = null,
        int previewRows = 1000, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await using var sc = await source.Server.OpenConnectionAsync(source.Database, ct).ConfigureAwait(false);
        await using var tc = await target.Server.OpenConnectionAsync(target.Database, ct).ConfigureAwait(false);

        var scols = await ColumnsAsync(sc, source, ct);
        var tcols = (await ColumnsAsync(tc, target, ct)).ToHashSet();
        var cols = scols.Where(tcols.Contains).ToList();
        if (cols.Count == 0) throw new InvalidOperationException("The tables have no columns in common.");

        var keys = keyColumns?.ToList() ?? new List<string>();
        if (keys.Count == 0)
        {
            var cat = new CatalogService(source.Server, source.Database);
            var rel = await cat.ResolveRelationAsync(source.Schema, source.Table, ct) ?? throw new InvalidOperationException($"Table {source.Display} not found.");
            keys = await cat.FindRowKeyAsync(rel.Oid, ct);
            if (keys.Count == 0) throw new InvalidOperationException("The source table has no primary key or unique key; choose key columns.");
        }
        foreach (var k in keys)
            if (!cols.Contains(k)) throw new InvalidOperationException($"Key column {k} is missing on one side.");

        var result = new DataCompareResult { Source = source, Target = target, Columns = cols, KeyColumns = keys };
        var keySel = string.Join(", ", keys.Select(k => Ident.Quote(k) + "::text"));
        var hashSql = $"select {keySel}, md5(row({string.Join(", ", cols.Select(Ident.Quote))})::text) from ";

        progress?.Report($"Hashing {target.Display}");
        var targetHashes = new Dictionary<string, (string?[] Key, string Hash)>(StringComparer.Ordinal);
        await using (var cmd = new NpgsqlCommand(hashSql + target.Qualified, tc))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var key = ReadKey(r, keys.Count);
                targetHashes[Join(key)] = (key, r.GetString(keys.Count));
                if (targetHashes.Count % 100_000 == 0) progress?.Report($"Hashing {target.Display}: {targetHashes.Count:N0} rows");
            }

        progress?.Report($"Comparing with {source.Display}");
        long n = 0;
        await using (var cmd = new NpgsqlCommand(hashSql + source.Qualified, sc))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
            {
                var key = ReadKey(r, keys.Count);
                var hash = r.GetString(keys.Count);
                if (!targetHashes.Remove(Join(key), out var t)) result.OnlyInSource.Add(key);
                else if (t.Hash != hash) result.Different.Add(key);
                else result.Identical++;
                if (++n % 100_000 == 0) progress?.Report($"Comparing: {n:N0} rows");
            }
        result.OnlyInTarget.AddRange(targetHashes.Values.Select(v => v.Key));

        // Preview: fetch the values of the first differing rows from both sides.
        progress?.Report("Loading differing rows");
        var budget = previewRows;
        async Task Preview(List<string?[]> keyList, DiffStatus status)
        {
            var take = keyList.Take(Math.Max(0, budget)).ToList();
            budget -= take.Count;
            if (take.Count == 0) return;
            var src = status != DiffStatus.OnlyInTarget ? await FetchAsync(sc, source, cols, keys, take, ct) : null;
            var tgt = status != DiffStatus.OnlyInSource ? await FetchAsync(tc, target, cols, keys, take, ct) : null;
            foreach (var k in take)
            {
                var j = Join(k);
                var s = src?.GetValueOrDefault(j);
                var t = tgt?.GetValueOrDefault(j);
                var changed = new HashSet<int>();
                if (s != null && t != null)
                    for (int i = 0; i < cols.Count; i++) if (s[i] != t[i]) changed.Add(i);
                result.Rows.Add(new DataDiffRow(status, k, s, t, changed));
            }
        }
        await Preview(result.Different, DiffStatus.Different);
        await Preview(result.OnlyInSource, DiffStatus.OnlyInSource);
        await Preview(result.OnlyInTarget, DiffStatus.OnlyInTarget);
        result.Elapsed = sw.Elapsed;
        return result;
    }

    /// <summary>Writes INSERT/UPDATE/DELETE statements that make the target equal to the source.</summary>
    public static async Task<int> WriteScriptAsync(DataCompareResult res, TextWriter w, DataSyncOptions? opt = null, CancellationToken ct = default)
    {
        opt ??= new DataSyncOptions();
        w.Write($"-- Data sync generated by DbMaster\n-- Source: {res.Source.Display}\n-- Target: {res.Target.Display}\n\nBEGIN;\n\n");
        var count = 0;
        await foreach (var st in StatementsAsync(res, opt, ct))
        {
            await w.WriteAsync(st).ConfigureAwait(false);
            await w.WriteAsync("\n").ConfigureAwait(false);
            count++;
        }
        w.Write("\nCOMMIT;\n");
        return count;
    }

    /// <summary>Applies the sync to the target in one transaction. Returns the number of statements executed.</summary>
    public static async Task<int> ApplyAsync(DataCompareResult res, DataSyncOptions? opt = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        opt ??= new DataSyncOptions();
        await using var c = await res.Target.Server.OpenConnectionAsync(res.Target.Database, ct).ConfigureAwait(false);
        await using var tx = await c.BeginTransactionAsync(ct).ConfigureAwait(false);
        var pending = new List<string>();
        var count = 0;
        async Task Flush()
        {
            if (pending.Count == 0) return;
            await using var batch = new NpgsqlBatch(c, tx);
            foreach (var s in pending) batch.BatchCommands.Add(new NpgsqlBatchCommand(s));
            await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            count += pending.Count;
            pending.Clear();
            progress?.Report($"Applied {count:N0} statements");
        }
        await foreach (var st in StatementsAsync(res, opt, ct))
        {
            pending.Add(st.TrimEnd(';'));
            if (pending.Count >= Batch) await Flush();
        }
        await Flush();
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return count;
    }

    private static async IAsyncEnumerable<string> StatementsAsync(DataCompareResult res, DataSyncOptions opt, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var cols = res.Columns;
        var keys = res.KeyColumns;
        var keyIdx = keys.Select(k => cols.IndexOf(k)).ToArray();
        var tq = res.Target.Qualified;
        var colList = string.Join(", ", cols.Select(Ident.Quote));
        string Where(string?[] key) => string.Join(" AND ", keys.Select((k, i) => key[i] == null ? $"{Ident.Quote(k)} IS NULL" : $"{Ident.Quote(k)} = {Ident.Literal(key[i])}"));

        if (opt.Delete)
            foreach (var k in res.OnlyInTarget) yield return $"DELETE FROM {tq} WHERE {Where(k)};";

        await using var sc = await res.Source.Server.OpenConnectionAsync(res.Source.Database, ct).ConfigureAwait(false);
        if (opt.Update && res.Different.Count > 0)
        {
            await using var tc = await res.Target.Server.OpenConnectionAsync(res.Target.Database, ct).ConfigureAwait(false);
            foreach (var chunk in res.Different.Chunk(Batch))
            {
                var src = await FetchAsync(sc, res.Source, cols, keys, chunk, ct);
                var tgt = await FetchAsync(tc, res.Target, cols, keys, chunk, ct);
                foreach (var k in chunk)
                {
                    var j = Join(k);
                    if (!src.TryGetValue(j, out var s)) continue;
                    tgt.TryGetValue(j, out var t);
                    var sets = cols.Select((c, i) => (c, i)).Where(x => !keyIdx.Contains(x.i) && (t == null || s[x.i] != t[x.i]))
                        .Select(x => $"{Ident.Quote(x.c)} = {Lit(s[x.i])}").ToList();
                    if (sets.Count > 0) yield return $"UPDATE {tq} SET {string.Join(", ", sets)} WHERE {Where(k)};";
                }
            }
        }
        if (opt.Insert)
            foreach (var chunk in res.OnlyInSource.Chunk(Batch))
            {
                var src = await FetchAsync(sc, res.Source, cols, keys, chunk, ct);
                foreach (var k in chunk)
                    if (src.TryGetValue(Join(k), out var s))
                        yield return $"INSERT INTO {tq} ({colList}) OVERRIDING SYSTEM VALUE VALUES ({string.Join(", ", s.Select(Lit))});";
            }
    }

    private static string Lit(string? v) => v == null ? "NULL" : Ident.Literal(v);

    private static async Task<List<string>> ColumnsAsync(NpgsqlConnection c, DataTableRef t, CancellationToken ct)
    {
        var cols = await Db.QueryAsync(c, $@"
select a.attname from pg_attribute a
where a.attrelid = $1::regclass and a.attnum > 0 and not a.attisdropped {(c.PostgreSqlVersion.Major >= 12 ? "and a.attgenerated = ''" : "")}
order by a.attnum", r => r.S(0), ct, t.Qualified);
        if (cols.Count == 0) throw new InvalidOperationException($"Table {t.Display} has no columns or does not exist.");
        return cols;
    }

    private static async Task<Dictionary<string, string?[]>> FetchAsync(NpgsqlConnection c, DataTableRef t, List<string> cols, List<string> keys, IReadOnlyCollection<string?[]> keyValues, CancellationToken ct)
    {
        var map = new Dictionary<string, string?[]>(StringComparer.Ordinal);
        var keyIdx = keys.Select(k => cols.IndexOf(k)).ToArray();
        foreach (var chunk in keyValues.Chunk(Batch))
        {
            var sb = new StringBuilder($"select {string.Join(", ", cols.Select(x => Ident.Quote(x) + "::text"))} from {t.Qualified} where ");
            if (keys.Count == 1)
                sb.Append($"{Ident.Quote(keys[0])} in ({string.Join(", ", chunk.Select(k => Ident.Literal(k[0])))})");
            else
                sb.Append($"({string.Join(", ", keys.Select(Ident.Quote))}) in ({string.Join(", ", chunk.Select(k => "(" + string.Join(", ", k.Select(Ident.Literal)) + ")"))})");
            await using var cmd = new NpgsqlCommand(sb.ToString(), c);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var row = new string?[cols.Count];
                for (int i = 0; i < cols.Count; i++) row[i] = r.IsDBNull(i) ? null : r.GetString(i);
                map[Join(keyIdx.Select(i => row[i]).ToArray())] = row;
            }
        }
        return map;
    }

    private static string?[] ReadKey(NpgsqlDataReader r, int n)
    {
        var k = new string?[n];
        for (int i = 0; i < n; i++) k[i] = r.IsDBNull(i) ? null : r.GetString(i);
        return k;
    }

    private static string Join(string?[] key) => key.Length == 1 ? key[0] ?? "\u0000" : string.Join("\u0001", key.Select(x => x ?? "\u0000"));
}
