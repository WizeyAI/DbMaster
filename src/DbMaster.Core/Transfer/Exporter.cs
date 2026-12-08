using System.Text;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Transfer;

public sealed record ExportOptions
{
    public TextFormat Format { get; init; } = TextFormat.Csv;
    public bool Header { get; init; } = true;
    public char Delimiter { get; init; } = ',';
    public string NullText { get; init; } = "";
    public bool Utf8Bom { get; init; }
    public string? InsertTableName { get; init; }
    public bool Xlsx { get; init; }
}

/// <summary>Streams a query or table to a file. CSV/TSV use COPY TO STDOUT; other formats stream rows through the formatters.</summary>
public static class Exporter
{
    public static async Task<long> ExportAsync(ServerSession server, string database, string query, string path, ExportOptions o,
        IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        await using var conn = await server.OpenConnectionAsync(database, ct);
        var body = query.Trim().TrimEnd(';');
        if (!o.Xlsx && o.Format is TextFormat.Csv or TextFormat.Tsv && o.NullText == "")
            return await CopyOutAsync(conn, body, path, o, progress, ct);

        await using var cmd = new NpgsqlCommand(body, conn) { AllResultTypesAreUnknown = true };
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var cols = Enumerable.Range(0, reader.FieldCount).Select(i => new FormatColumn(reader.GetName(i), reader.GetDataTypeName(i), reader.GetDataTypeOID(i))).ToList();
        long count = 0;
        IEnumerable<string?[]> Rows()
        {
            while (reader.Read())
            {
                ct.ThrowIfCancellationRequested();
                var row = new string?[reader.FieldCount];
                for (int i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetString(i);
                count++;
                if (count % 10000 == 0) progress?.Report(new TransferProgress(count, 0));
                yield return row;
            }
        }
        await Task.Run(() =>
        {
            if (o.Xlsx) XlsxWriter.Write(path, cols, Rows(), o.InsertTableName ?? "Export");
            else
            {
                using var w = new StreamWriter(path, false, new UTF8Encoding(o.Utf8Bom), 1 << 16);
                TextFormats.Write(w, o.Format, cols, Rows(), o.Header, o.InsertTableName ?? "table_name", o.NullText, o.Delimiter);
            }
        }, ct);
        progress?.Report(new TransferProgress(count, 1, "done"));
        return count;
    }

    private static async Task<long> CopyOutAsync(NpgsqlConnection conn, string query, string path, ExportOptions o, IProgress<TransferProgress>? progress, CancellationToken ct)
    {
        var delim = o.Format == TextFormat.Tsv ? '\t' : o.Delimiter;
        var copy = $"COPY ({query}) TO STDOUT (FORMAT csv{(o.Header ? ", HEADER" : "")}, DELIMITER {Ident.Literal(delim.ToString())})";
        using var reader = await conn.BeginTextExportAsync(copy, ct);
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        await using var w = new StreamWriter(fs, new UTF8Encoding(o.Utf8Bom), 1 << 16);
        var buf = new char[1 << 15];
        long records = 0;
        bool inQuotes = false;
        int read;
        while ((read = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            for (int i = 0; i < read; i++)
            {
                if (buf[i] == '"') inQuotes = !inQuotes;
                else if (buf[i] == '\n' && !inQuotes) records++;
            }
            await w.WriteAsync(buf, 0, read);
            progress?.Report(new TransferProgress(records - (o.Header ? 1 : 0), 0));
        }
        var rows = records - (o.Header ? 1 : 0);
        progress?.Report(new TransferProgress(rows, 1, "done"));
        return rows;
    }

    public static string Extension(TextFormat f, bool xlsx) => xlsx ? "xlsx" : f switch
    {
        TextFormat.Csv => "csv", TextFormat.Tsv => "tsv", TextFormat.Json => "json", TextFormat.JsonLines => "jsonl", TextFormat.SqlInsert => "sql",
        TextFormat.Markdown => "md", TextFormat.Html => "html", TextFormat.Xml => "xml", _ => "txt",
    };
}
