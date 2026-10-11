using System.Text;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Ddl;

public enum PartitionBoundKind { Range, List, Hash, Default }

/// <summary>SQL for declarative partitioning and foreign data (postgres_fdw and friends).</summary>
public static class PartitionSql
{
    private static string Q(string s) => Ident.Quote(s);
    private static string L(string? s) => Ident.Literal(s);

    /// <summary>The FOR VALUES clause. Range/list values are SQL expressions (literals already quoted by the user or numbers).</summary>
    public static string Bound(PartitionBoundKind kind, string? from = null, string? to = null, string? inList = null, int modulus = 0, int remainder = 0) => kind switch
    {
        PartitionBoundKind.Range => $"FOR VALUES FROM ({ValueList(from)}) TO ({ValueList(to)})",
        PartitionBoundKind.List => $"FOR VALUES IN ({ValueList(inList)})",
        PartitionBoundKind.Hash => $"FOR VALUES WITH (MODULUS {modulus}, REMAINDER {remainder})",
        _ => "DEFAULT",
    };

    /// <summary>Quotes plain words as literals but keeps numbers, MINVALUE/MAXVALUE, already-quoted text and expressions.</summary>
    public static string ValueList(string? values)
    {
        if (string.IsNullOrWhiteSpace(values)) return "";
        var parts = SplitTopLevel(values);
        return string.Join(", ", parts.Select(v =>
        {
            var t = v.Trim();
            if (t.Length == 0) return t;
            if (t.StartsWith('\'') || t.Contains('(') || t.Contains("::")) return t;
            if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)) return t;
            if (t.Equals("MINVALUE", StringComparison.OrdinalIgnoreCase) || t.Equals("MAXVALUE", StringComparison.OrdinalIgnoreCase) || t.Equals("NULL", StringComparison.OrdinalIgnoreCase))
                return t.ToUpperInvariant();
            return L(t);
        }));
    }

    private static List<string> SplitTopLevel(string s)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        int depth = 0; bool quote = false;
        foreach (var ch in s)
        {
            if (ch == '\'' ) quote = !quote;
            if (!quote && ch == '(') depth++;
            if (!quote && ch == ')') depth--;
            if (!quote && depth == 0 && ch == ',') { parts.Add(sb.ToString()); sb.Clear(); continue; }
            sb.Append(ch);
        }
        parts.Add(sb.ToString());
        return parts;
    }

    public static string CreatePartition(string parentQualified, string schema, string name, string bound, string? subPartitionBy = null, string? tablespace = null)
    {
        var sb = new StringBuilder($"CREATE TABLE {Ident.Qualified(schema, name)}\n    PARTITION OF {parentQualified}\n    {bound}");
        if (!string.IsNullOrWhiteSpace(subPartitionBy)) sb.Append($"\n    PARTITION BY {subPartitionBy}");
        if (!string.IsNullOrWhiteSpace(tablespace)) sb.Append($"\n    TABLESPACE {Q(tablespace)}");
        return sb.Append(';').ToString();
    }

    public static string Attach(string parentQualified, string tableQualified, string bound) =>
        $"ALTER TABLE {parentQualified}\n    ATTACH PARTITION {tableQualified} {bound};";

    public static string Detach(string parentQualified, string partitionQualified, bool concurrently, bool finalize = false) =>
        finalize
            ? $"ALTER TABLE {parentQualified} DETACH PARTITION {partitionQualified} FINALIZE;"
            : $"ALTER TABLE {parentQualified} DETACH PARTITION {partitionQualified}{(concurrently ? " CONCURRENTLY" : "")};";

    /// <summary>Monthly range partitions covering [start, start + months).</summary>
    public static List<string> MonthlyPartitions(string parentQualified, string schema, string baseName, DateOnly start, int months)
    {
        var list = new List<string>();
        var d = new DateOnly(start.Year, start.Month, 1);
        for (int i = 0; i < months; i++, d = d.AddMonths(1))
        {
            var next = d.AddMonths(1);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            list.Add(CreatePartition(parentQualified, schema, $"{baseName}_{d.ToString("yyyy_MM", inv)}",
                $"FOR VALUES FROM ('{d.ToString("yyyy-MM-dd", inv)}') TO ('{next.ToString("yyyy-MM-dd", inv)}')"));
        }
        return list;
    }

    // ------------------------------------------------------------------ foreign data

    public static string Options(IEnumerable<KeyValuePair<string, string>> opts)
    {
        var list = opts.Where(o => !string.IsNullOrWhiteSpace(o.Value)).Select(o => $"{Q(o.Key)} {L(o.Value)}").ToList();
        return list.Count == 0 ? "" : $" OPTIONS ({string.Join(", ", list)})";
    }

    public static string CreateServer(string name, string wrapper, IEnumerable<KeyValuePair<string, string>> options) =>
        $"CREATE SERVER {Q(name)}\n    FOREIGN DATA WRAPPER {Q(wrapper)}{Options(options)};";

    public static string CreateUserMapping(string user, string server, IEnumerable<KeyValuePair<string, string>> options) =>
        $"CREATE USER MAPPING FOR {(user is "PUBLIC" or "CURRENT_USER" ? user : Q(user))}\n    SERVER {Q(server)}{Options(options)};";

    public static string ImportForeignSchema(string remoteSchema, string server, string localSchema, IReadOnlyCollection<string>? limitTo = null, bool except = false) =>
        $"IMPORT FOREIGN SCHEMA {Q(remoteSchema)}" +
        (limitTo is { Count: > 0 } ? $"\n    {(except ? "EXCEPT" : "LIMIT TO")} ({string.Join(", ", limitTo.Select(Q))})" : "") +
        $"\n    FROM SERVER {Q(server)} INTO {Q(localSchema)};";
}
