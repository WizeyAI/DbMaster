using System.Diagnostics;
using System.Text;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Transfer;

public sealed record TransferProgress(long Rows, double Fraction, string? Message = null);

public sealed record ColumnMapping(string Source, string? Target, string Type = "text");

public sealed class ImportOptions
{
    public string Schema { get; set; } = "public";
    public string Table { get; set; } = "";
    public bool CreateTable { get; set; }
    public List<ColumnMapping> Mapping { get; set; } = new();
    public bool Truncate { get; set; }
    /// <summary>Wrap create/truncate/COPY in one transaction so a failure leaves the target untouched.</summary>
    public bool SingleTransaction { get; set; } = true;
    public long MaxRows { get; set; }
    public string QualifiedTable => Ident.Qualified(Schema, Table);
}

public sealed class ImportResult
{
    public long Rows { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string? Error { get; set; }
    public bool Success => Error == null;
}

/// <summary>Bulk import through COPY ... FROM STDIN (CSV framing), the fastest path PostgreSQL offers.</summary>
public static class Importer
{
    public static string CreateTableSql(ImportOptions o) =>
        $"CREATE TABLE {o.QualifiedTable} (\n    {string.Join(",\n    ", o.Mapping.Where(m => m.Target != null).Select(m => $"{Ident.Quote(m.Target!)} {m.Type}"))}\n)";

    public static async Task<ImportResult> ImportAsync(ServerSession server, string database, IRowSource source, ImportOptions o,
        IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var result = new ImportResult();
        var map = o.Mapping.Select((m, i) => (m, idx: source.Columns.ToList().IndexOf(m.Source))).Where(x => x.m.Target != null && x.idx >= 0).ToList();
        if (map.Count == 0) { result.Error = "No columns are mapped."; return result; }
        await using var conn = await server.OpenConnectionAsync(database, ct);
        NpgsqlTransaction? tx = o.SingleTransaction ? await conn.BeginTransactionAsync(ct) : null;
        try
        {
            if (o.CreateTable)
                await using (var c = new NpgsqlCommand(CreateTableSql(o), conn, tx)) await c.ExecuteNonQueryAsync(ct);
            if (o.Truncate)
                await using (var c = new NpgsqlCommand($"TRUNCATE {o.QualifiedTable}", conn, tx)) await c.ExecuteNonQueryAsync(ct);

            var copy = $"COPY {o.QualifiedTable} ({string.Join(", ", map.Select(x => Ident.Quote(x.m.Target!)))}) FROM STDIN (FORMAT csv)";
            long n = 0;
            await using (var writer = await conn.BeginTextImportAsync(copy, ct))
            {
                var line = new StringBuilder(256);
                foreach (var row in source.Rows())
                {
                    if (ct.IsCancellationRequested) { await writer.DisposeAsync(); throw new OperationCanceledException(ct); }
                    line.Clear();
                    for (int k = 0; k < map.Count; k++)
                    {
                        if (k > 0) line.Append(',');
                        var v = row[map[k].idx];
                        if (v == null) continue;          // unquoted empty = NULL in CSV COPY
                        line.Append('"').Append(v.Replace("\"", "\"\"")).Append('"');
                    }
                    line.Append('\n');
                    await writer.WriteAsync(line.ToString());
                    n++;
                    if (n % 5000 == 0) progress?.Report(new TransferProgress(n, source.Progress));
                    if (o.MaxRows > 0 && n >= o.MaxRows) break;
                }
            }
            if (tx != null) await tx.CommitAsync(ct);
            result.Rows = n;
            progress?.Report(new TransferProgress(n, 1, "done"));
        }
        catch (PostgresException pe)
        {
            if (tx != null) try { await tx.RollbackAsync(CancellationToken.None); } catch { }
            result.Error = pe.MessageText + (pe.Where != null ? "\n" + pe.Where : "") + (pe.Detail != null ? "\n" + pe.Detail : "");
        }
        catch (OperationCanceledException)
        {
            if (tx != null) try { await tx.RollbackAsync(CancellationToken.None); } catch { }
            result.Error = "Cancelled. Nothing was imported." + (tx == null ? " (rows written before cancelling may remain)" : "");
        }
        result.Elapsed = sw.Elapsed;
        return result;
    }
}
