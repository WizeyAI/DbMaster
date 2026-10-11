using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Ddl;
using DbMaster.Core.Sql;
using System.Text.RegularExpressions;
using Npgsql;

namespace DbMaster.Core.Transfer;

public sealed class CopyTableOptions
{
    public string TargetSchema { get; set; } = "public";
    public string TargetTable { get; set; } = "";
    public bool CreateTable { get; set; } = true;
    public bool Truncate { get; set; }
    public bool CopyIndexes { get; set; } = true;
    public string? Where { get; set; }
}

/// <summary>Copies a table between connections by piping COPY TO STDOUT into COPY FROM STDIN (binary when the target is created here).</summary>
public static class TableCopier
{
    public static async Task<long> CopyAsync(ServerSession src, string srcDb, DbObject table, ServerSession dst, string dstDb, CopyTableOptions o,
        IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var srcCat = new CatalogService(src, srcDb);
        var def = await DdlExecutor.LoadTableDefAsync(srcCat, table, ct);
        var cols = def.Columns.Where(c => c.Generated == null).Select(c => c.Name).ToList();
        var target = Ident.Qualified(o.TargetSchema, o.TargetTable);
        await using var dconn = await dst.OpenConnectionAsync(dstDb, ct);
        await using var tx = await dconn.BeginTransactionAsync(ct);
        if (o.CreateTable)
        {
            // serial defaults point at source sequences: turn them into identity columns on the target
            var tdef = def with
            {
                Schema = o.TargetSchema, Name = o.TargetTable, Comment = def.Comment,
                Columns = def.Columns.Select(c => c.Default?.StartsWith("nextval(") == true ? c with { Default = null, Identity = "d" } : c).ToList(),
            };
            await using (var c = new NpgsqlCommand($"CREATE SCHEMA IF NOT EXISTS {Ident.Quote(o.TargetSchema)}", dconn, tx)) await c.ExecuteNonQueryAsync(ct);
            foreach (var st in SqlSplitter.Split(DdlBuilder.CreateTable(tdef)))
                await using (var c = new NpgsqlCommand(st.Text, dconn, tx)) await c.ExecuteNonQueryAsync(ct);
        }
        if (o.Truncate)
            await using (var c = new NpgsqlCommand($"TRUNCATE {target}", dconn, tx)) await c.ExecuteNonQueryAsync(ct);

        var colList = string.Join(", ", cols.Select(Ident.Quote));
        var select = string.IsNullOrWhiteSpace(o.Where) ? $"{table.QualifiedName} ({colList})" : $"(SELECT {colList} FROM {table.QualifiedName} WHERE {o.Where})";
        await using (var sconn = await src.OpenConnectionAsync(srcDb, ct))
        {
            long bytes = 0;
            void Report() => progress?.Report(new TransferProgress(0, 0, $"{bytes / (1024 * 1024.0):0.0} MB copied"));
            if (o.CreateTable)
            {
                // the target was created from the source definition, so the types match exactly: binary is fastest
                await using var outStream = await sconn.BeginRawBinaryCopyAsync($"COPY {select} TO STDOUT (FORMAT binary)", ct);
                await using var inStream = await dconn.BeginRawBinaryCopyAsync($"COPY {target} ({colList}) FROM STDIN (FORMAT binary)", ct);
                var buffer = new byte[1 << 16];
                int n;
                while ((n = await outStream.ReadAsync(buffer, ct)) > 0)
                {
                    await inStream.WriteAsync(buffer.AsMemory(0, n), ct);
                    bytes += n;
                    Report();
                }
            }
            else
            {
                // an existing table may declare slightly different types (int vs bigint, varchar vs text): text COPY lets the server convert
                using var reader = await sconn.BeginTextExportAsync($"COPY {select} TO STDOUT (FORMAT text)", ct);
                await using var writer = await dconn.BeginTextImportAsync($"COPY {target} ({colList}) FROM STDIN (FORMAT text)", ct);
                var buffer = new char[1 << 15];
                int n;
                while ((n = await reader.ReadAsync(buffer.AsMemory(), ct)) > 0)
                {
                    await writer.WriteAsync(buffer.AsMemory(0, n), ct);
                    bytes += n;
                    Report();
                }
            }
        }

        // identity columns continue after the copied values (a failure here must not abort the transaction: savepoints)
        foreach (var c in def.Columns.Where(c => c.Identity != "" || c.Default?.StartsWith("nextval(") == true))
        {
            var sql = $"SELECT setval(pg_get_serial_sequence({Ident.Literal(target)}, {Ident.Literal(c.Name)}), coalesce(max({Ident.Quote(c.Name)}), 0) + 1, false) FROM {target}";
            await TryInTransactionAsync(dconn, tx, sql, ct); // no sequence: nothing to do
        }
        if (o.CreateTable && o.CopyIndexes)
        {
            foreach (var idx in (await srcCat.ListIndexesAsync(table.Oid, ct)).Where(i => !i.IsConstraint))
            {
                // pg_get_indexdef: CREATE [UNIQUE] INDEX name ON [ONLY] schema.table USING ...; the target gets a generated name
                var ddl = Regex.Replace(idx.Definition, "^CREATE (UNIQUE )?INDEX \\S+ ON (?:ONLY )?" + IdentPattern + "(?:\\." + IdentPattern + ")? ",
                    m => $"CREATE {m.Groups[1].Value}INDEX ON {target} ");
                await TryInTransactionAsync(dconn, tx, ddl, ct); // an index that cannot be built here (missing extension, function) is skipped
            }
        }
        await tx.CommitAsync(ct);
        var rows = await Db.ScalarAsync<long>(dconn, $"SELECT count(*) FROM {target}", ct);
        progress?.Report(new TransferProgress(rows, 1, "done"));
        return rows;
    }

    /// <summary>A quoted (with doubled quotes inside) or bare identifier.</summary>
    private const string IdentPattern = "(?:\"(?:[^\"]|\"\")*\"|[^\\s\".]+)";

    /// <summary>Runs an optional statement inside the transaction; on a server error only that statement is rolled back.</summary>
    private static async Task<bool> TryInTransactionAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using (var sp = new NpgsqlCommand("SAVEPOINT dbm_step", conn, tx)) await sp.ExecuteNonQueryAsync(ct);
        try
        {
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            await cmd.ExecuteNonQueryAsync(ct);
            await using (var rel = new NpgsqlCommand("RELEASE SAVEPOINT dbm_step", conn, tx)) await rel.ExecuteNonQueryAsync(ct);
            return true;
        }
        catch (PostgresException)
        {
            await using var rb = new NpgsqlCommand("ROLLBACK TO SAVEPOINT dbm_step", conn, tx);
            await rb.ExecuteNonQueryAsync(ct);
            return false;
        }
    }
}
