using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Ddl;

public sealed record DdlResult(bool Success, string? Error, string? FailedStatement, int StatementsRun)
{
    /// <summary>NOTICE / WARNING messages the server sent (e.g. "database x does not exist, skipping").</summary>
    public IReadOnlyList<string> Notices { get; init; } = Array.Empty<string>();
}

public static class DdlExecutor
{
    /// <summary>
    /// Runs a script in a single transaction when every statement allows it (so a failure leaves nothing half-done);
    /// statements such as CREATE DATABASE or CREATE INDEX CONCURRENTLY run on their own.
    /// </summary>
    public static async Task<DdlResult> ExecuteAsync(ServerSession server, string database, string script, CancellationToken ct = default)
    {
        var statements = SqlSplitter.Split(script).Select(s => s.Text).ToList();
        if (statements.Count == 0) return new DdlResult(true, null, null, 0);
        bool transactional = statements.All(s => !StatementClassifier.CannotRunInTransaction(s));
        await using var conn = await server.OpenConnectionAsync(database, ct);
        var notices = new List<string>();
        conn.Notice += (_, e) => notices.Add($"{e.Notice.Severity}: {e.Notice.MessageText}" + (e.Notice.Detail != null ? "\nDETAIL: " + e.Notice.Detail : ""));
        NpgsqlTransaction? tx = transactional && statements.Count > 1 ? await conn.BeginTransactionAsync(ct) : null;
        int run = 0;
        foreach (var st in statements)
        {
            // a database being renamed / dropped / moved / copied must have no other sessions, this app's included
            var exclusiveDb = StatementClassifier.ExclusiveDatabase(st);
            if (exclusiveDb != null && exclusiveDb != database) server.ReleaseDatabase(exclusiveDb);
            try
            {
                await using var cmd = new NpgsqlCommand(st, conn, tx);
                await cmd.ExecuteNonQueryAsync(ct);
                run++;
            }
            catch (PostgresException pe)
            {
                if (tx != null) await tx.RollbackAsync(CancellationToken.None);
                var msg = pe.MessageText + (pe.Detail != null ? "\nDETAIL: " + pe.Detail : "") + (pe.Hint != null ? "\nHINT: " + pe.Hint : "");
                if (pe.SqlState == PostgresErrorCodes.ObjectInUse && exclusiveDb != null)
                    msg += await server.ExplainDatabaseInUseAsync(database, exclusiveDb, CancellationToken.None);
                else if (exclusiveDb != null && exclusiveDb == database)
                    msg += $"\nThe statement runs while connected to \"{database}\" itself; it has to run from another database.";
                if (!transactional && run > 0) msg += $"\n\n{run} statement(s) before this one were already applied.";
                return new DdlResult(false, msg, st, run) { Notices = notices };
            }
        }
        if (tx != null) await tx.CommitAsync(ct);
        return new DdlResult(true, null, null, run) { Notices = notices };
    }

    public static async Task<TableDef> LoadTableDefAsync(CatalogService cat, DbObject table, CancellationToken ct = default)
    {
        var cols = await cat.ListColumnsAsync(table.Oid, ct);
        var cons = await cat.ListConstraintsAsync(table.Oid, ct);
        var pk = cons.FirstOrDefault(c => c.Type == 'p');
        var uniques = cons.Where(c => c.Type == 'u' && !c.Columns.Contains(',')).Select(c => c.Columns).ToHashSet();
        var comment = await cat.WithConnAsync(c => Db.ScalarAsync<string>(c, "select obj_description($1, 'pg_class')", ct, table.Oid), ct);
        return new TableDef
        {
            Schema = table.Schema,
            Name = table.Name,
            PrimaryKeyName = pk?.Name,
            Comment = comment,
            Columns = cols.Select(c => new ColumnDef
            {
                Name = c.Name, OriginalName = c.Name, Type = c.DataType, NotNull = c.NotNull,
                Default = c.Identity == "" && c.Generated == "" ? c.Default : null,
                Identity = c.Identity, Generated = c.Generated != "" ? c.Default : null,
                Collation = c.Collation, Comment = c.Comment, PrimaryKey = c.IsPrimaryKey, Unique = uniques.Contains(c.Name),
            }).ToList(),
        };
    }
}
