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

        // EXPLAIN ANALYZE runs the statement: classify what is explained.
        if (verb == "EXPLAIN")
        {
            var em = Regex.Match(body, @"^\s*EXPLAIN\s*(\((?<opts>[^)]*)\))?\s*(?<kw>(?:(?:ANALYZE|ANALYSE|VERBOSE)\s+)*)(?<rest>.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (em.Success)
            {
                bool analyze = Regex.IsMatch(em.Groups["opts"].Value + " " + em.Groups["kw"].Value, @"\bANALY[SZ]E\b(?!\s*(false|off|0)\b)", RegexOptions.IgnoreCase);
                var inner = Classify(em.Groups["rest"].Value);
                if (analyze && inner.Kind is StatementKind.Dml or StatementKind.Ddl)
                    return inner with { Verb = "EXPLAIN ANALYZE " + inner.Verb, Tx = TxEffect.None };
            }
            return new(StatementKind.Query, verb, TxEffect.None, false, null);
        }

        // WITH ... can wrap any DML; find the main verb after the CTE list roughly.
        if (verb == "WITH")
        {
            var mm = Regex.Match(body, @"\)\s*(SELECT|INSERT|UPDATE|DELETE|MERGE)\b", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            verb = mm.Success ? mm.Groups[1].Value.ToUpperInvariant() : "SELECT";
            // a data-modifying CTE (WITH d AS (DELETE ... RETURNING *) SELECT ...) still writes
            if (verb == "SELECT" && Regex.IsMatch(body, @"\(\s*(INSERT\s+INTO|UPDATE\s+\S+\s+SET|DELETE\s+FROM|MERGE\s+INTO)\b", RegexOptions.IgnoreCase))
                return new(StatementKind.Dml, "WITH", TxEffect.None, false, null);
        }

        switch (verb)
        {
            case "SELECT": case "VALUES": case "TABLE": case "SHOW": case "FETCH":
                return new(StatementKind.Query, verb, TxEffect.None, false, null);
            case "INSERT": case "COPY": case "MERGE":
                return new(StatementKind.Dml, verb, TxEffect.None, false, null);
            case "UPDATE": case "DELETE":
            {
                // WHERE counts only at the top level: a subquery's WHERE does not restrict the rows changed
                bool noWhere = !WhereWord().IsMatch(TopLevel(body));
                return new(StatementKind.Dml, verb, TxEffect.None, noWhere, noWhere ? $"{verb} without WHERE affects every row." : null);
            }
            case "BEGIN":
                return new(StatementKind.Transaction, verb, TxEffect.Begin, false, null);
            case "START":
                return new(StatementKind.Transaction, verb, second == "TRANSACTION" ? TxEffect.Begin : TxEffect.None, false, null);
            case "COMMIT": case "END":
                // COMMIT PREPARED leaves the current transaction alone; COMMIT AND CHAIN starts a new one at once
                return new(StatementKind.Transaction, verb, second == "PREPARED" ? TxEffect.None : AndChain(body) ? TxEffect.Begin : TxEffect.Commit, false, null);
            case "ROLLBACK": case "ABORT":
                return new(StatementKind.Transaction, verb, second is "TO" or "PREPARED" ? TxEffect.None : AndChain(body) ? TxEffect.Begin : TxEffect.Rollback, false, null);
            case "PREPARE":
                // PREPARE TRANSACTION ends the current transaction; PREPARE name AS ... is a prepared statement
                return new(StatementKind.Transaction, verb, second == "TRANSACTION" ? TxEffect.Commit : TxEffect.None, false, null);
            case "SAVEPOINT": case "RELEASE":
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
        return Regex.IsMatch(b, @"^\s*(VACUUM|CREATE\s+DATABASE|DROP\s+DATABASE|CREATE\s+TABLESPACE|DROP\s+TABLESPACE|ALTER\s+SYSTEM|REINDEX\s+(SYSTEM|DATABASE)|CREATE\s+(UNIQUE\s+)?INDEX\s+CONCURRENTLY|DROP\s+INDEX\s+CONCURRENTLY|REINDEX\s+.*CONCURRENTLY|CREATE\s+SUBSCRIPTION|DROP\s+SUBSCRIPTION|ALTER\s+TYPE\s+.*ADD\s+VALUE|ALTER\s+DATABASE\s+.*\bSET\s+TABLESPACE|DISCARD\s+ALL|ALTER\s+TABLE\s+.*DETACH\s+PARTITION\s+.*CONCURRENTLY)\b",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
    }

    private const string IdentPattern = @"(?:""(?:[^""]|"""")+""|[A-Za-z_\u0080-￿][\w$\u0080-￿]*)";

    [GeneratedRegex(@"^\s*(?:ALTER\s+DATABASE\s+(?<n>" + IdentPattern + @")\s+(?:RENAME\s+TO|SET\s+TABLESPACE)\b" +
                    @"|DROP\s+DATABASE\s+(?:IF\s+EXISTS\s+)?(?<n>" + IdentPattern + @")" +
                    @"|CREATE\s+DATABASE\s+" + IdentPattern + @"\s.*?\bTEMPLATE\s*=?\s*(?<n>" + IdentPattern + @"))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ExclusiveDatabaseStatement();

    /// <summary>
    /// The database a statement needs to have no other sessions on (ALTER DATABASE … RENAME TO / SET TABLESPACE,
    /// DROP DATABASE, CREATE DATABASE … TEMPLATE x), with quotes removed and case folded like PostgreSQL does; otherwise null.
    /// </summary>
    public static string? ExclusiveDatabase(string statement)
    {
        var m = ExclusiveDatabaseStatement().Match(SqlSplitter.StripLeadingComments(statement));
        if (!m.Success) return null;
        var n = m.Groups["n"].Value;
        return n.StartsWith('"') ? n[1..^1].Replace("\"\"", "\"") : n.ToLowerInvariant();
    }

    private static bool AndChain(string body) => Regex.IsMatch(body, @"\bAND\s+CHAIN\b", RegexOptions.IgnoreCase) && !Regex.IsMatch(body, @"\bAND\s+NO\s+CHAIN\b", RegexOptions.IgnoreCase);

    /// <summary>Strings, comments and quoted identifiers replaced by placeholders, so keywords inside them do not count.</summary>
    private static string StripStrings(string s) => Regex.Replace(s, @"'([^']|'')*'|\$(\w*)\$.*?\$\2\$|--[^\n]*|/\*.*?\*/|""([^""]|"""")*""", m => m.Value.StartsWith('"') ? "x" : "''", RegexOptions.Singleline);

    /// <summary>The statement with every parenthesised part removed (subqueries, function arguments).</summary>
    private static string TopLevel(string s)
    {
        string prev;
        do { prev = s; s = Regex.Replace(s, @"\([^()]*\)", " "); } while (s != prev);
        return s;
    }
}
