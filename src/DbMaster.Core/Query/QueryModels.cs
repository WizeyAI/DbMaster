namespace DbMaster.Core.Query;

public sealed class ResultColumn
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string TypeName { get; init; } = "";
    public uint TypeOid { get; init; }
    /// <summary>Source table OID when the column comes straight from a table (0 otherwise).</summary>
    public uint TableOid { get; init; }
    public short? ColumnAttnum { get; init; }

    public bool IsNumeric => TypeOid is 20 or 21 or 23 or 26 or 700 or 701 or 1700 or 790 || TypeName is "bigint" or "integer" or "smallint" or "numeric" or "real" or "double precision" or "oid" or "money";
    public bool IsBoolean => TypeOid == 16;
    public bool IsJson => TypeOid is 114 or 3802;
    public bool IsBinary => TypeOid == 17;
    public bool IsDateTime => TypeOid is 1082 or 1083 or 1114 or 1184 or 1266 or 1186;
}

public sealed class QueryResult
{
    public int Index { get; init; }
    public string Statement { get; init; } = "";
    public int StatementOffset { get; init; }
    public List<ResultColumn> Columns { get; } = new();
    public List<string?[]> Rows { get; } = new();
    public long RecordsAffected { get; set; } = -1;
    public string? CommandTag { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Truncated { get; set; }
    /// <summary>Rows read from the server (sinks may or may not keep them in <see cref="Rows"/>).</summary>
    public long RowCount { get; set; }
    public bool HasRows => Columns.Count > 0;
}

public enum MessageLevel { Info, Notice, Warning, Error, Success }

public sealed record QueryMessage(MessageLevel Level, string Text, string? Detail = null, string? Hint = null,
    int? ScriptPosition = null, string? SqlState = null, string? Where = null)
{
    public DateTime Time { get; init; } = DateTime.Now;
}

public enum TxState { Idle, InTransaction, Failed }

public sealed class ExecOptions
{
    /// <summary>Maximum rows kept in memory per result set (0 = unlimited).</summary>
    public int MaxRows { get; set; } = 100_000;
    public bool StopOnError { get; set; } = true;
    /// <summary>Offset of the executed text inside the editor, so error positions map back to the editor.</summary>
    public int ScriptOffset { get; set; }
    public int MaxCellChars { get; set; } = 4 * 1024 * 1024;
}

public sealed class ExecutionSummary
{
    public int StatementsRun { get; set; }
    public int Errors { get; set; }
    public TimeSpan Elapsed { get; set; }
    public bool Cancelled { get; set; }
    public long TotalRows { get; set; }
}

public interface IQuerySink
{
    void ResultStarted(QueryResult result);
    void RowsArrived(QueryResult result, IReadOnlyList<string?[]> rows);
    void ResultCompleted(QueryResult result);
    void Message(QueryMessage message);
}

/// <summary>Collects everything in memory (used by tests and background tools).</summary>
public sealed class CollectingSink : IQuerySink
{
    public List<QueryResult> Results { get; } = new();
    public List<QueryMessage> Messages { get; } = new();
    public void ResultStarted(QueryResult result) => Results.Add(result);
    public void RowsArrived(QueryResult result, IReadOnlyList<string?[]> rows) => result.Rows.AddRange(rows);
    public void ResultCompleted(QueryResult result) { }
    public void Message(QueryMessage message) => Messages.Add(message);
}
