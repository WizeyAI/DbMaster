using System.Text;
using DbMaster.Core.Connections;
using Npgsql;

namespace DbMaster.Core.Query;

public sealed class ScriptRunOptions
{
    public bool StopOnError { get; set; } = true;
    public bool SingleTransaction { get; set; }
}

public sealed record ScriptProgress(long Statements, long Errors, double Fraction, string? Current);

public sealed class ScriptRunResult
{
    public long Statements { get; set; }
    public long Errors { get; set; }
    public List<string> Messages { get; } = new();
    public bool Cancelled { get; set; }
    public TimeSpan Elapsed { get; set; }
}

/// <summary>
/// Runs a SQL file of any size without loading it into memory: statements are read incrementally, psql meta-commands
/// (\connect, \restrict ...) are skipped with a note, and COPY ... FROM stdin blocks (as written by pg_dump) are streamed.
/// </summary>
public static class ScriptRunner
{
    public static async Task<ScriptRunResult> RunFileAsync(ServerSession server, string database, string path, ScriptRunOptions o,
        IProgress<ScriptProgress>? progress, Action<string>? log, CancellationToken ct)
    {
        var res = new ScriptRunResult();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using var tr = new StreamReader(fs, Encoding.UTF8, true, 1 << 16);
        var reader = new SqlStreamReader(tr);
        await using var conn = await server.OpenConnectionAsync(database, ct);
        conn.Notice += (_, e) => log?.Invoke($"{e.Notice.Severity}: {e.Notice.MessageText}");
        NpgsqlTransaction? tx = o.SingleTransaction ? await conn.BeginTransactionAsync(ct) : null;
        try
        {
            while (true)
            {
                if (ct.IsCancellationRequested) { res.Cancelled = true; break; }
                var item = reader.Next();
                if (item == null) break;
                if (item.Value.IsMeta)
                {
                    log?.Invoke("skipped psql command: " + item.Value.Text.Trim());
                    continue;
                }
                var sql = item.Value.Text;
                res.Statements++;
                bool copyDataConsumed = false;
                try
                {
                    if (SqlStreamReader.IsCopyFromStdin(sql))
                    {
                        await using var w = await conn.BeginTextImportAsync(Sql.SqlSplitter.StripLeadingComments(sql).TrimEnd().TrimEnd(';'), ct);
                        foreach (var line in reader.ReadCopyData()) await w.WriteAsync(line + "\n");
                        copyDataConsumed = true; // a COPY error surfaces when the writer is disposed, i.e. after the data was read
                    }
                    else
                    {
                        await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 0 };
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                }
                catch (PostgresException pe)
                {
                    res.Errors++;
                    var msg = $"ERROR at statement {res.Statements} (line {item.Value.Line}): {pe.MessageText}";
                    res.Messages.Add(msg);
                    log?.Invoke(msg);
                    if (SqlStreamReader.IsCopyFromStdin(sql) && !copyDataConsumed) foreach (var _ in reader.ReadCopyData()) { } // skip the data block
                    if (o.StopOnError || tx != null) break;
                }
                if (res.Statements % 50 == 0) progress?.Report(new ScriptProgress(res.Statements, res.Errors, fs.Length == 0 ? 1 : (double)fs.Position / fs.Length, Short(sql)));
            }
            if (tx != null)
            {
                if (res.Errors == 0 && !res.Cancelled) await tx.CommitAsync(CancellationToken.None);
                else { await tx.RollbackAsync(CancellationToken.None); log?.Invoke("Transaction rolled back."); }
            }
        }
        catch (OperationCanceledException) { res.Cancelled = true; }
        res.Elapsed = sw.Elapsed;
        progress?.Report(new ScriptProgress(res.Statements, res.Errors, 1, null));
        return res;
    }

    private static string Short(string s)
    {
        var one = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return one.Length > 120 ? one[..120] + "…" : one;
    }
}

/// <summary>Incremental statement reader (same lexical rules as <see cref="Sql.SqlSplitter"/>) over a TextReader.</summary>
public sealed class SqlStreamReader
{
    private readonly TextReader _r;
    private string? _pendingLine;
    private int _line;

    public SqlStreamReader(TextReader r) => _r = r;

    public readonly record struct Item(string Text, bool IsMeta, int Line);

    public static bool IsCopyFromStdin(string sql) =>
        System.Text.RegularExpressions.Regex.IsMatch(Sql.SqlSplitter.StripLeadingComments(sql), @"^\s*COPY\s.+\sFROM\s+STDIN\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

    private string? ReadLine()
    {
        if (_pendingLine != null) { var l = _pendingLine; _pendingLine = null; return l; }
        var line = _r.ReadLine();
        if (line != null) _line++;
        return line;
    }

    public IEnumerable<string> ReadCopyData()
    {
        string? line;
        while ((line = ReadLine()) != null)
        {
            if (line == "\\.") yield break;
            yield return line;
        }
    }

    public Item? Next()
    {
        var sb = new StringBuilder();
        bool inSingle = false, inDouble = false, escapeString = false, atomic = false;
        int block = 0, caseDepth = 0, startLine = 0;
        string? dollar = null, prevWord = null;
        bool hasContent = false;
        string? line;
        while ((line = ReadLine()) != null)
        {
            if (!hasContent && !inSingle && dollar == null && block == 0 && line.TrimStart().StartsWith('\\'))
                return new Item(line, true, _line);
            int i = 0;
            int n = line.Length;
            while (i < n)
            {
                char c = line[i];
                if (block > 0)
                {
                    if (c == '*' && i + 1 < n && line[i + 1] == '/') { block--; i += 2; continue; }
                    if (c == '/' && i + 1 < n && line[i + 1] == '*') { block++; i += 2; continue; }
                    i++; continue;
                }
                if (inSingle)
                {
                    if (escapeString && c == '\\') { i += 2; continue; }
                    if (c == '\'') { if (i + 1 < n && line[i + 1] == '\'') { i += 2; continue; } inSingle = false; }
                    i++; continue;
                }
                if (inDouble) { if (c == '"') inDouble = false; i++; continue; }
                if (dollar != null)
                {
                    if (c == '$' && string.CompareOrdinal(line, i, dollar, 0, dollar.Length) == 0) { i += dollar.Length; dollar = null; continue; }
                    i++; continue;
                }
                if (c == '-' && i + 1 < n && line[i + 1] == '-') break;
                if (c == '/' && i + 1 < n && line[i + 1] == '*') { block++; i += 2; continue; }
                if (char.IsWhiteSpace(c)) { i++; continue; }
                if (!hasContent) { hasContent = true; startLine = _line; }
                if (c == '\'') { inSingle = true; escapeString = i > 0 && (line[i - 1] == 'E' || line[i - 1] == 'e'); i++; prevWord = null; continue; }
                if (c == '"') { inDouble = true; i++; prevWord = null; continue; }
                if (c == '$' && (i == 0 || !(char.IsLetterOrDigit(line[i - 1]) || line[i - 1] == '_')))
                {
                    int j = i + 1;
                    while (j < n && (char.IsLetterOrDigit(line[j]) || line[j] == '_')) j++;
                    if (j < n && line[j] == '$' && (j == i + 1 || !char.IsDigit(line[i + 1]))) { dollar = line.Substring(i, j - i + 1); i = j + 1; continue; }
                }
                if (char.IsLetter(c) || c == '_')
                {
                    int ws = i;
                    while (i < n && (char.IsLetterOrDigit(line[i]) || line[i] == '_' || line[i] == '$')) i++;
                    var w = line[ws..i].ToUpperInvariant();
                    if (w == "ATOMIC" && prevWord == "BEGIN") atomic = true;
                    else if (atomic && w == "CASE") caseDepth++;
                    else if (atomic && w == "END") { if (caseDepth > 0) caseDepth--; else atomic = false; }
                    prevWord = w;
                    continue;
                }
                if (c == ';' && !atomic)
                {
                    sb.Append(line, 0, i + 1);
                    var rest = line[(i + 1)..];
                    if (rest.Trim().Length > 0) { _pendingLine = rest; }
                    return new Item(sb.ToString().Trim(), false, startLine);
                }
                prevWord = null;
                i++;
            }
            sb.Append(line).Append('\n');
        }
        var tail = sb.ToString().Trim();
        return hasContent && tail.Length > 0 ? new Item(tail, false, startLine) : null;
    }
}
