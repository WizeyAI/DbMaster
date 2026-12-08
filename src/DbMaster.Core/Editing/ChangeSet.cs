using System.Text;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Editing;

public enum ChangeKind { Insert, Update, Delete }

public sealed record EditColumn(string Name, string Type, bool IsGenerated = false, bool IsIdentityAlways = false);

/// <summary>How rows are identified: by key columns (primary or unique key), or by ctid when the table has none.</summary>
public sealed record RowIdentity(IReadOnlyList<string> KeyColumns, bool UseCtid)
{
    public static RowIdentity Ctid { get; } = new(Array.Empty<string>(), true);
    public bool IsValid => UseCtid || KeyColumns.Count > 0;
}

public sealed class RowChange
{
    public ChangeKind Kind { get; init; }
    /// <summary>New values by column (insert/update). A value of <see cref="ChangeSet.Default"/> means DEFAULT.</summary>
    public Dictionary<string, string?> Values { get; } = new();
    /// <summary>Original key values (update/delete), or the ctid.</summary>
    public Dictionary<string, string?> Key { get; } = new();
    public object? Tag { get; init; }
}

public sealed record ApplyResult(bool Success, string? Error, int Statement, IReadOnlyList<string?[]?> Returned, IReadOnlyList<string> ReturnedColumns);

/// <summary>Turns grid edits into parameter-free SQL (with explicit casts) and applies them atomically.</summary>
public static class ChangeSet
{
    /// <summary>Sentinel meaning "use the column default".</summary>
    public const string Default = "\u0000DEFAULT\u0000";

    public static string Literal(string? value, string type)
    {
        if (value == null) return "NULL";
        if (value == Default) return "DEFAULT";
        var lit = Ident.Literal(value);
        return type is "text" or "character varying" or "unknown" || type.StartsWith("character varying(") ? lit : $"{lit}::{type}";
    }

    private static string Where(RowChange c, RowIdentity id, IReadOnlyDictionary<string, EditColumn> cols)
    {
        if (id.UseCtid) return $"ctid = {Ident.Literal(c.Key["ctid"])}::tid";
        return string.Join(" AND ", id.KeyColumns.Select(k =>
        {
            var v = c.Key.GetValueOrDefault(k);
            return v == null ? $"{Ident.Quote(k)} IS NULL" : $"{Ident.Quote(k)} = {Literal(v, cols.TryGetValue(k, out var col) ? col.Type : "text")}";
        }));
    }

    public static List<string> BuildStatements(string qualifiedTable, IReadOnlyList<EditColumn> columns, RowIdentity id, IEnumerable<RowChange> changes, bool returning = true)
    {
        var cols = columns.ToDictionary(c => c.Name);
        var list = new List<string>();
        var ret = returning ? (id.UseCtid ? " RETURNING ctid, *" : " RETURNING *") : "";
        foreach (var c in changes)
        {
            switch (c.Kind)
            {
                case ChangeKind.Insert:
                {
                    var set = c.Values.Where(kv => cols.ContainsKey(kv.Key) && !cols[kv.Key].IsGenerated
                                                   && !(cols[kv.Key].IsIdentityAlways && (kv.Value == null || kv.Value == Default))).ToList();
                    if (set.Count == 0) { list.Add($"INSERT INTO {qualifiedTable} DEFAULT VALUES{ret}"); break; }
                    var insert = $"INSERT INTO {qualifiedTable} ({string.Join(", ", set.Select(kv => Ident.Quote(kv.Key)))})";
                    var values = $"VALUES ({string.Join(", ", set.Select(kv => Literal(kv.Value, cols[kv.Key].Type)))})";
                    var overridden = set.Where(kv => cols[kv.Key].IsIdentityAlways).Select(kv => kv.Key).ToList();
                    if (overridden.Count == 0) { list.Add($"{insert}\n{values}{ret}"); break; }
                    list.Add(OverridingInsert(qualifiedTable, insert, values, overridden, id.UseCtid, returning));
                    break;
                }
                case ChangeKind.Update:
                {
                    var set = c.Values.Where(kv => cols.ContainsKey(kv.Key) && !cols[kv.Key].IsGenerated).ToList();
                    if (set.Count == 0) continue;
                    list.Add($"UPDATE {qualifiedTable}\nSET {string.Join(", ", set.Select(kv => $"{Ident.Quote(kv.Key)} = {Literal(kv.Value, cols[kv.Key].Type)}"))}\nWHERE {Where(c, id, cols)}{ret}");
                    break;
                }
                case ChangeKind.Delete:
                    list.Add($"DELETE FROM {qualifiedTable}\nWHERE {Where(c, id, cols)}");
                    break;
            }
        }
        return list;
    }

    /// <summary>
    /// A value typed into a GENERATED ALWAYS identity column needs OVERRIDING SYSTEM VALUE. The identity
    /// sequence does not see such values, so the same statement moves it past the inserted value; otherwise the
    /// next row that takes the default would collide with it.
    /// </summary>
    private static string OverridingInsert(string table, string insert, string values, List<string> identityColumns, bool ctid, bool returning)
    {
        var bumps = identityColumns.Select((col, i) =>
            $"bump{i} AS (SELECT setval(s.seq, ins.{Ident.Quote(col)}::bigint) FROM ins, (SELECT pg_get_serial_sequence({Ident.Literal(table)}, {Ident.Literal(col)})::regclass AS seq) s\n" +
            $"  WHERE ins.{Ident.Quote(col)}::bigint > coalesce(pg_sequence_last_value(s.seq), 0))");
        // the bump CTEs must be read by the main query (an unread or join-removed CTE never runs)
        var joins = string.Concat(identityColumns.Select((_, i) => $", (SELECT count(*) AS n FROM bump{i}) b{i}"));
        var used = string.Join(" AND ", identityColumns.Select((_, i) => $"b{i}.n >= 0"));
        return $"WITH ins AS (\n{insert} OVERRIDING SYSTEM VALUE\n{values}\nRETURNING {(ctid ? "ctid, *" : "*")}),\n{string.Join(",\n", bumps)}\n" +
               $"SELECT {(returning ? "ins.*" : "1")} FROM ins{joins} WHERE {used}";
    }

    public static string Preview(IEnumerable<string> statements)
    {
        var sb = new StringBuilder("BEGIN;\n\n");
        foreach (var s in statements) sb.Append(s).Append(";\n\n");
        sb.Append("COMMIT;");
        return sb.ToString();
    }

    /// <summary>
    /// Runs all statements in one transaction. Each UPDATE/DELETE must touch exactly one row, otherwise everything is
    /// rolled back (the row was changed or deleted by someone else, or the key is not unique).
    /// </summary>
    /// <summary>Rolls back unless the connection already died, which rolled the transaction back on the server anyway.</summary>
    private static async Task RollbackAsync(NpgsqlTransaction tx)
    {
        try { await tx.RollbackAsync(CancellationToken.None); }
        catch (Exception e) when (e is ObjectDisposedException or NpgsqlException or InvalidOperationException) { }
    }

    public static async Task<ApplyResult> ApplyAsync(NpgsqlConnection conn, IReadOnlyList<string> statements, CancellationToken ct = default)
    {
        var returned = new List<string?[]?>();
        List<string> retCols = new();
        NpgsqlTransaction tx;
        try { tx = await conn.BeginTransactionAsync(ct); }
        catch (NpgsqlException ne) { return new ApplyResult(false, ne.Message + " Nothing was saved.", 0, returned, retCols); }
        try
        {
            for (int i = 0; i < statements.Count; i++)
            {
                try
                {
                    await using var cmd = new NpgsqlCommand(statements[i], conn, tx) { AllResultTypesAreUnknown = true };
                    await using var r = await cmd.ExecuteReaderAsync(ct);
                    string?[]? row = null;
                    int n = 0;
                    while (await r.ReadAsync(ct))
                    {
                        n++;
                        row = new string?[r.FieldCount];
                        for (int k = 0; k < r.FieldCount; k++) row[k] = r.IsDBNull(k) ? null : r.GetString(k);
                        if (retCols.Count == 0) for (int k = 0; k < r.FieldCount; k++) retCols.Add(r.GetName(k));
                    }
                    await r.DisposeAsync();
                    long affected = r.RecordsAffected;
                    bool isDml = statements[i].StartsWith("UPDATE", StringComparison.Ordinal) || statements[i].StartsWith("DELETE", StringComparison.Ordinal);
                    if (isDml && affected != 1)
                    {
                        await RollbackAsync(tx);
                        return new ApplyResult(false, affected == 0
                            ? "The row was not found (it may have been changed or deleted by someone else). Nothing was saved."
                            : $"The row key matched {affected} rows. Nothing was saved.", i, returned, retCols);
                    }
                    returned.Add(row);
                }
                catch (PostgresException pe)
                {
                    await RollbackAsync(tx);
                    return new ApplyResult(false, pe.MessageText + (pe.Detail != null ? "\n" + pe.Detail : "") + (pe.Hint != null ? "\nHINT: " + pe.Hint : ""), i, returned, retCols);
                }
                catch (NpgsqlException ne)
                {
                    // connection dropped or timed out: the transaction is gone with it
                    await RollbackAsync(tx);
                    return new ApplyResult(false, ne.Message + " Nothing was saved.", i, returned, retCols);
                }
            }
            await tx.CommitAsync(ct);
            return new ApplyResult(true, null, statements.Count, returned, retCols);
        }
        finally
        {
            // a transaction whose connection died is already gone; disposing it must not throw over the real error
            try { await tx.DisposeAsync(); } catch (Exception e) when (e is ObjectDisposedException or NpgsqlException) { }
        }
    }
}
