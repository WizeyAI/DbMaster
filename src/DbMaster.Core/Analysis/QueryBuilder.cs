using System.Globalization;
using System.Text;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Analysis;

public sealed class QbTable
{
    public uint Oid { get; init; }
    public string Schema { get; init; } = "";
    public string Name { get; init; } = "";
    public string Alias { get; set; } = "";
    public List<string> Columns { get; init; } = new();
    public string Qualified => Ident.Qualified(Schema, Name);
}

public sealed class QbJoin
{
    public string Kind { get; set; } = "JOIN";
    public QbTable Left { get; init; } = null!;
    public QbTable Right { get; init; } = null!;
    public string[] LeftColumns { get; init; } = Array.Empty<string>();
    public string[] RightColumns { get; init; } = Array.Empty<string>();
    public static IReadOnlyList<string> Kinds { get; } = new[] { "JOIN", "LEFT JOIN", "RIGHT JOIN", "FULL JOIN" };
    public string Condition => string.Join(" AND ", LeftColumns.Select((c, i) => $"{Ident.Quote(Left.Alias)}.{Ident.Quote(c)} = {Ident.Quote(Right.Alias)}.{Ident.Quote(RightColumns[i])}"));
}

public sealed class QbColumn
{
    public QbTable Table { get; init; } = null!;
    public string Column { get; init; } = "";
    /// <summary>None, COUNT, SUM, AVG, MIN, MAX, COUNT DISTINCT.</summary>
    public string Aggregate { get; set; } = "";
    public string Alias { get; set; } = "";
    public bool Output { get; set; } = true;
    /// <summary>"", "ASC" or "DESC".</summary>
    public string Sort { get; set; } = "";
    public static IReadOnlyList<string> Aggregates { get; } = new[] { "", "COUNT", "COUNT DISTINCT", "SUM", "AVG", "MIN", "MAX" };
    public static IReadOnlyList<string> Sorts { get; } = new[] { "", "ASC", "DESC" };

    public string Reference => Column == "*" ? $"{Ident.Quote(Table.Alias)}.*" : $"{Ident.Quote(Table.Alias)}.{Ident.Quote(Column)}";
    public string Expression => Aggregate switch
    {
        "" => Reference,
        "COUNT DISTINCT" => $"count(DISTINCT {Reference})",
        _ => $"{Aggregate.ToLowerInvariant()}({Reference})",
    };
}

public sealed class QbFilter
{
    public QbTable Table { get; set; } = null!;
    public string Column { get; set; } = "";
    public string Operator { get; set; } = "=";
    public string Value { get; set; } = "";
    public static IReadOnlyList<string> Operators { get; } = new[] { "=", "<>", "<", "<=", ">", ">=", "LIKE", "ILIKE", "IN", "NOT IN", "IS NULL", "IS NOT NULL", "BETWEEN" };

    public string Sql
    {
        get
        {
            var col = $"{Ident.Quote(Table.Alias)}.{Ident.Quote(Column)}";
            return Operator switch
            {
                "IS NULL" or "IS NOT NULL" => $"{col} {Operator}",
                "IN" or "NOT IN" => $"{col} {Operator} ({string.Join(", ", Value.Split(',').Select(v => Lit(v.Trim())))})",
                "BETWEEN" when Value.Split(new[] { " and ", " AND ", "," }, 2, StringSplitOptions.TrimEntries) is { Length: 2 } p => $"{col} BETWEEN {Lit(p[0])} AND {Lit(p[1])}",
                _ => $"{col} {Operator} {Lit(Value)}",
            };
        }
    }

    private static string Lit(string v) =>
        double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || v is "true" or "false" or "null" || (v.StartsWith('\'') && v.EndsWith('\'') && v.Length > 1)
            ? v : Ident.Literal(v);
}

/// <summary>Model behind the visual query builder: tables joined along foreign keys, picked columns, filters, grouping and sorting.</summary>
public sealed class QueryBuilderModel
{
    public List<QbTable> Tables { get; } = new();
    public List<QbJoin> Joins { get; } = new();
    public List<QbColumn> Columns { get; } = new();
    public List<QbFilter> Filters { get; } = new();
    public bool MatchAll { get; set; } = true;
    public bool Distinct { get; set; }
    public int? Limit { get; set; } = 1000;

    /// <summary>Adds a table and joins it to an already-added table along a foreign key when one exists.</summary>
    public QbTable AddTable(uint oid, string schema, string name, IEnumerable<string> columns, IEnumerable<ForeignKeyLink> fks)
    {
        var alias = UniqueAlias(name);
        var t = new QbTable { Oid = oid, Schema = schema, Name = name, Alias = alias, Columns = columns.ToList() };
        var links = fks.ToList();
        foreach (var other in Tables)
        {
            var fk = links.FirstOrDefault(f => f.FromTable == oid && f.ToTable == other.Oid);
            if (fk != null) { Joins.Add(new QbJoin { Left = other, LeftColumns = fk.ToColumns, Right = t, RightColumns = fk.FromColumns }); break; }
            fk = links.FirstOrDefault(f => f.FromTable == other.Oid && f.ToTable == oid);
            if (fk != null) { Joins.Add(new QbJoin { Left = other, LeftColumns = fk.FromColumns, Right = t, RightColumns = fk.ToColumns }); break; }
        }
        Tables.Add(t);
        return t;
    }

    public void RemoveTable(QbTable t)
    {
        Tables.Remove(t);
        Joins.RemoveAll(j => j.Left == t || j.Right == t);
        Columns.RemoveAll(c => c.Table == t);
        Filters.RemoveAll(f => f.Table == t);
    }

    private string UniqueAlias(string name)
    {
        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var basis = parts.Length > 1 ? string.Concat(parts.Select(p => p[0])) : name.Length > 0 ? name[..1] : "t";
        basis = new string(basis.ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch == '_').ToArray());
        if (basis.Length == 0 || char.IsDigit(basis[0])) basis = "t" + basis;
        var alias = basis;
        for (int i = 2; Tables.Any(t => t.Alias == alias); i++) alias = basis + i;
        return alias;
    }

    public string ToSql()
    {
        if (Tables.Count == 0) return "";
        var sb = new StringBuilder("SELECT ");
        if (Distinct) sb.Append("DISTINCT ");
        var outCols = Columns.Where(c => c.Output).ToList();
        sb.Append(outCols.Count == 0
            ? "*"
            : string.Join(",\n       ", outCols.Select(c => c.Expression + (c.Alias.Length > 0 ? " AS " + Ident.Quote(c.Alias) : ""))));

        sb.Append("\nFROM ").Append(Tables[0].Qualified).Append(' ').Append(Ident.Quote(Tables[0].Alias));
        var placed = new HashSet<QbTable> { Tables[0] };
        foreach (var t in Tables.Skip(1))
        {
            var j = Joins.FirstOrDefault(x => x.Right == t && placed.Contains(x.Left)) ?? Joins.FirstOrDefault(x => x.Left == t && placed.Contains(x.Right));
            if (j == null)
                sb.Append("\nCROSS JOIN ").Append(t.Qualified).Append(' ').Append(Ident.Quote(t.Alias));
            else
            {
                sb.Append('\n').Append(j.Kind).Append(' ').Append(t.Qualified).Append(' ').Append(Ident.Quote(t.Alias)).Append(" ON ").Append(j.Condition);
                // Extra joins between already-placed tables become additional conditions.
                foreach (var extra in Joins.Where(x => x != j && ((x.Right == t && placed.Contains(x.Left)) || (x.Left == t && placed.Contains(x.Right)))))
                    sb.Append(" AND ").Append(extra.Condition);
            }
            placed.Add(t);
        }
        var filters = Filters.Where(f => f.Column.Length > 0).ToList();
        if (filters.Count > 0)
            sb.Append("\nWHERE ").Append(string.Join(MatchAll ? "\n  AND " : "\n   OR ", filters.Select(f => f.Sql)));
        if (outCols.Any(c => c.Aggregate.Length > 0))
        {
            var group = outCols.Where(c => c.Aggregate.Length == 0 && c.Column != "*").Select(c => c.Reference).Distinct().ToList();
            if (group.Count > 0) sb.Append("\nGROUP BY ").Append(string.Join(", ", group));
        }
        var sorts = Columns.Where(c => c.Sort.Length > 0 && c.Column != "*").ToList();
        if (sorts.Count > 0) sb.Append("\nORDER BY ").Append(string.Join(", ", sorts.Select(c => (c.Aggregate.Length > 0 ? c.Expression : c.Reference) + (c.Sort == "DESC" ? " DESC" : ""))));
        if (Limit is > 0) sb.Append("\nLIMIT ").Append(Limit.Value.ToString(CultureInfo.InvariantCulture));
        return sb.Append(';').ToString();
    }
}
