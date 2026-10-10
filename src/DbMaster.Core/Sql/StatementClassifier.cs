using System.Text.RegularExpressions;

namespace DbMaster.Core.Sql;

public enum StatementKind { Query, Dml, Ddl, Transaction, Utility, Other }

public enum TxEffect { None, Begin, Commit, Rollback }

public sealed record StatementInfo(StatementKind Kind, string Verb, TxEffect Tx, bool IsDestructive, string? Warning);

public static partial class StatementClassifier
{
    [GeneratedRegex(@"^\s*(\w+)(?:\s+(\w+))?", RegexOptions.IgnoreCase)]
    private static partial Regex FirstWords();

    [GeneratedRegex(@"\bWHERE\b", RegexOptions.IgnoreCase)]
    private static partial Regex WhereWord();

    public static StatementInfo Classify(string statement)
    {
        var body = StripStrings(SqlSplitter.StripLeadingComments(statement));
        var m = FirstWords().Match(body);
        var verb = m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
        var second = m.Success && m.Groups[2].Success ? m.Groups[2].Value.ToUpperInvariant() : "";

        // WITH ... can wrap any DML; find the main verb after the CTE list roughly.
        if (verb == "WITH")
        {
            var mm = Regex.Match(body, @"\)\s*(SELECT|INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            verb = mm.Success ? mm.Groups[1].Value.ToUpperInvariant() : "SELECT";
        }

        switch (verb)
        {
            case "SELECT": case "VALUES": case "TABLE": case "SHOW": case "EXPLAIN": case "FETCH":
                return new(StatementKind.Query, verb, TxEffect.None, false, null);
            case "INSERT": case "COPY": case "MERGE":
                return new(StatementKind.Dml, verb, TxEffect.None, false, null);
            case "UPDATE": case "DELETE":
            {
                bool noWhere = !WhereWord().IsMatch(body);
                return new(StatementKind.Dml, verb, TxEffect.None, noWhere, noWhere ? $"{verb} without WHERE affects every row." : null);
            }
            case "BEGIN":
                return new(StatementKind.Transaction, verb, TxEffect.Begin, false, null);
            case "START":
                return new(StatementKind.Transaction, verb, second == "TRANSACTION" ? TxEffect.Begin : TxEffect.None, false, null);
            case "COMMIT": case "END":
                return new(StatementKind.Transaction, verb, TxEffect.Commit, false, null);
            case "ROLLBACK": case "ABORT":
                return new(StatementKind.Transaction, verb, second == "TO" ? TxEffect.None : TxEffect.Rollback, false, null);
            case "SAVEPOINT": case "RELEASE": case "PREPARE":
                return new(StatementKind.Transaction, verb, TxEffect.None, false, null);
            case "DROP":
                return new(StatementKind.Ddl, verb, TxEffect.None, true, "DROP permanently removes objects" + (Regex.IsMatch(body, @"\bCASCADE\b", RegexOptions.IgnoreCase) ? " and everything that depends on them (CASCADE)." : "."));
            case "TRUNCATE":
                return new(StatementKind.Ddl, verb, TxEffect.None, true, "TRUNCATE removes all rows.");
            case "CREATE": case "ALTER": case "COMMENT": case "GRANT": case "REVOKE": case "REINDEX": case "CLUSTER": case "REFRESH": case "SECURITY":
                return new(StatementKind.Ddl, verb, TxEffect.None, false, null);
            case "VACUUM": case "ANALYZE": case "ANALYSE": case "SET": case "RESET": case "LISTEN": case "NOTIFY": case "UNLISTEN": case "DISCARD": case "LOAD": case "CHECKPOINT": case "DO": case "CALL":
                return new(StatementKind.Utility, verb, TxEffect.None, false, null);
            default:
                return new(StatementKind.Other, verb, TxEffect.None, false, null);
        }
    }

    /// <summary>Statements that PostgreSQL refuses to run inside a transaction block.</summary>
    public static bool CannotRunInTransaction(string statement)
    {
        var b = SqlSplitter.StripLeadingComments(statement);
        return Regex.IsMatch(b, @"^\s*(VACUUM|CREATE\s+DATABASE|DROP\s+DATABASE|CREATE\s+TABLESPACE|DROP\s+TABLESPACE|ALTER\s+SYSTEM|REINDEX\s+(SYSTEM|DATABASE)|CREATE\s+(UNIQUE\s+)?INDEX\s+CONCURRENTLY|DROP\s+INDEX\s+CONCURRENTLY|REINDEX\s+.*CONCURRENTLY|CREATE\s+SUBSCRIPTION|DROP\s+SUBSCRIPTION|ALTER\s+TYPE\s+.*ADD\s+VALUE|ALTER\s+DATABASE\s+.*\bSET\s+TABLESPACE)\b",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    private static string StripStrings(string s) => Regex.Replace(s, @"'([^']|'')*'|\$(\w*)\$.*?\$\2\$|--[^\n]*", "''", RegexOptions.Singleline);
}
