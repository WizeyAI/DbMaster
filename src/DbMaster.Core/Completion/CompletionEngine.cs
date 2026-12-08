using DbMaster.Core.Sql;

namespace DbMaster.Core.Completion;

public enum CompletionKind { Keyword, Schema, Table, View, Column, Function, Alias, Join, Type, Snippet, Value, Picker }

public sealed record CompletionItem(string Label, string InsertText, CompletionKind Kind, string? Detail = null, int Priority = 50)
{
    public string? Description { get; init; }
}

public sealed record CompletionResult(int ReplaceStart, int ReplaceLength, IReadOnlyList<CompletionItem> Items);

/// <summary>A column on the left of a comparison (<c>created_at = |</c>), used for value suggestions.</summary>
public sealed record ValueContext(string Column, string Type, string Operator);

public sealed record TableRef(string? Schema, string Name, string? Alias, CachedRelation? Relation)
{
    public string Handle => Alias ?? Name;
}

/// <summary>Context-aware SQL completion over a <see cref="SchemaCache"/>. Pure CPU, no I/O.</summary>
public static class CompletionEngine
{
    public static readonly string[] Keywords =
    {
        "SELECT","FROM","WHERE","AND","OR","NOT","IN","IS","NULL","AS","ON","JOIN","LEFT JOIN","RIGHT JOIN","FULL JOIN","INNER JOIN","CROSS JOIN",
        "LATERAL","GROUP BY","ORDER BY","HAVING","LIMIT","OFFSET","UNION","UNION ALL","INTERSECT","EXCEPT","DISTINCT","DISTINCT ON","CASE","WHEN",
        "THEN","ELSE","END","INSERT INTO","VALUES","UPDATE","SET","DELETE FROM","RETURNING","CREATE TABLE","CREATE VIEW","CREATE INDEX",
        "CREATE MATERIALIZED VIEW","CREATE FUNCTION","CREATE OR REPLACE","ALTER TABLE","DROP TABLE","TRUNCATE","WITH","RECURSIVE","ASC","DESC",
        "NULLS FIRST","NULLS LAST","LIKE","ILIKE","BETWEEN","EXISTS","ANY","ALL","TRUE","FALSE","CAST","COALESCE","NULLIF","OVER","PARTITION BY",
        "WINDOW","FILTER","FETCH FIRST","ROWS ONLY","ON CONFLICT","DO NOTHING","DO UPDATE SET","EXCLUDED","BEGIN","COMMIT","ROLLBACK",
        "EXPLAIN","ANALYZE","EXPLAIN (ANALYZE, BUFFERS)","VACUUM","REINDEX","GRANT","REVOKE","COMMENT ON","USING","DEFAULT","PRIMARY KEY",
        "REFERENCES","FOREIGN KEY","UNIQUE","CHECK","CONSTRAINT","CASCADE","RESTRICT","IF EXISTS","IF NOT EXISTS","SIMILAR TO","IS DISTINCT FROM",
        "INTERVAL","CURRENT_DATE","CURRENT_TIMESTAMP","NOW()","MERGE INTO","WHEN MATCHED THEN","WHEN NOT MATCHED THEN","TABLESAMPLE","FOR UPDATE",
        "SKIP LOCKED","NOWAIT","COPY","SHOW","SET LOCAL","RESET",
    };

    private static readonly HashSet<string> RelationKeywords = new(StringComparer.OrdinalIgnoreCase) { "FROM", "JOIN", "UPDATE", "INTO", "TABLE", "TRUNCATE", "USING" };
    private static readonly HashSet<string> ClauseEnd = new(StringComparer.OrdinalIgnoreCase)
    {
        "WHERE","GROUP","ORDER","HAVING","LIMIT","OFFSET","UNION","INTERSECT","EXCEPT","ON","JOIN","LEFT","RIGHT","FULL","INNER","CROSS",
        "NATURAL","SET","VALUES","RETURNING","WINDOW","FETCH","FOR","SELECT","USING","LATERAL","DEFAULT","OUTER",
    };

    /// <summary>Insert text of picker items; the editor opens a calendar instead of inserting it.</summary>
    public const string PickDate = "\u0001date", PickUnix = "\u0001unix";

    private static readonly HashSet<string> Comparisons = new() { "=", "<", ">", "<=", ">=", "<>", "!=" };

    /// <summary>The column being compared at the caret, if any: <c>col = |</c>, <c>t.col &gt;= |</c>, <c>col BETWEEN | AND |</c>.</summary>
    public static ValueContext? ValueContextAt(string text, int caret, SchemaCache? cache)
    {
        if (cache == null) return null;
        caret = Math.Clamp(caret, 0, text.Length);
        var stmt = SqlSplitter.AtCaret(text, caret);
        int stmtStart = stmt != null && caret >= stmt.Value.Start ? stmt.Value.Start : caret;
        int stmtEnd = stmt != null && caret <= stmt.Value.End ? stmt.Value.End : text.Length;
        int ws = caret;
        while (ws > stmtStart && (char.IsLetterOrDigit(text[ws - 1]) || text[ws - 1] is '_' or '\'' or '-' or ':')) ws--;
        var tokens = SqlLexer.Tokenize(text[stmtStart..ws]);
        if (tokens.Count < 2) return null;
        int opIndex;
        string op;
        var lastTok = tokens[^1];
        if (lastTok.Kind == TokenKind.Operator && Comparisons.Contains(lastTok.Text)) { opIndex = tokens.Count - 1; op = lastTok.Text; }
        else if (lastTok.Is("BETWEEN")) { opIndex = tokens.Count - 1; op = "BETWEEN"; }
        else if (lastTok.Is("AND") && BetweenBefore(tokens) is int b) { opIndex = b; op = "BETWEEN"; }
        else return null;
        int ci = opIndex - 1;
        if (ci < 0 || tokens[ci].Kind is not (TokenKind.Word or TokenKind.QuotedIdent)) return null;
        var column = SqlLexer.Unquote(tokens[ci]);
        string? qualifier = ci >= 2 && tokens[ci - 1].Text == "." ? SqlLexer.Unquote(tokens[ci - 2]) : null;
        var refs = ParseTableRefs(text[stmtStart..Math.Max(stmtStart, stmtEnd)], cache);
        foreach (var r in refs.Where(r => r.Relation != null && (qualifier == null || string.Equals(r.Handle, qualifier, StringComparison.OrdinalIgnoreCase))))
        {
            var col = r.Relation!.Columns.FirstOrDefault(c => string.Equals(c.Name, column, StringComparison.OrdinalIgnoreCase));
            if (col != null) return new ValueContext(col.Name, col.Type, op);
        }
        return null;
    }

    /// <summary>For "x BETWEEN low AND |": the index of BETWEEN, scanning back over the lower bound expression.</summary>
    private static int? BetweenBefore(List<SqlToken> tokens)
    {
        int depth = 0;
        for (int i = tokens.Count - 2; i >= 0; i--)
        {
            var t = tokens[i];
            if (t.Text == ")") depth++;
            else if (t.Text == "(") { if (depth == 0) return null; depth--; }
            else if (depth == 0 && t.Kind == TokenKind.Word)
            {
                if (t.Is("BETWEEN")) return i;
                if (t.Is("AND") || t.Is("OR") || t.Is("WHERE") || t.Is("ON") || ClauseEnd.Contains(t.Text)) return null;
            }
        }
        return null;
    }

    /// <summary>Suggestions for the value side of a comparison with a date/time column (or an integer Unix-time column).</summary>
    public static List<CompletionItem> ValueSuggestions(ValueContext ctx)
    {
        var items = new List<CompletionItem>();
        var kind = Editing.Temporal.KindOf(ctx.Type);
        var now = DateTime.Now;
        if (kind != Editing.TemporalKind.None)
        {
            items.Add(new CompletionItem("Pick date and time…", PickDate, CompletionKind.Picker, "calendar", 100) { Description = "Choose a date and time and insert it as a literal" });
            items.Add(new CompletionItem("From Unix time…", PickUnix, CompletionKind.Picker, "convert", 99) { Description = "Paste a Unix timestamp (seconds or milliseconds) and insert the date" });
            if (kind == Editing.TemporalKind.Time)
            {
                items.Add(new CompletionItem("localtime", "localtime", CompletionKind.Value, "time now", 98));
                var t = "'" + now.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + "'";
                items.Add(new CompletionItem(t, t, CompletionKind.Value, "this time", 97));
                return items;
            }
            items.Add(new CompletionItem("now()", "now()", CompletionKind.Value, "current date and time", 98));
            items.Add(new CompletionItem("current_date", "current_date", CompletionKind.Value, "today", 97));
            items.Add(new CompletionItem("date_trunc('day', now())", "date_trunc('day', now())", CompletionKind.Value, "start of today", 96));
            foreach (var (span, label) in new[] { ("1 hour", "an hour ago"), ("1 day", "a day ago"), ("7 days", "a week ago"), ("30 days", "30 days ago") })
                items.Add(new CompletionItem($"now() - interval '{span}'", $"now() - interval '{span}'", CompletionKind.Value, label, 95));
            var today = Editing.Temporal.Format(kind == Editing.TemporalKind.Date ? kind : kind, now.Date, kind == Editing.TemporalKind.TimestampTz ? TimeZoneInfo.Local.GetUtcOffset(now) : null);
            items.Add(new CompletionItem($"'{today}'", $"'{today}'", CompletionKind.Value, "today, as a literal", 94));
            if (ctx.Operator == "BETWEEN")
                items.Add(new CompletionItem("date_trunc('month', now()) AND now()", "date_trunc('month', now()) AND now()", CompletionKind.Value, "this month so far", 93));
        }
        else if (Editing.Temporal.IsInteger(ctx.Type) && LooksLikeTime(ctx.Column))
        {
            items.Add(new CompletionItem("Pick a date as Unix time…", PickUnix, CompletionKind.Picker, "calendar → seconds", 100) { Description = "Choose a date and insert it as a Unix timestamp" });
            items.Add(new CompletionItem("extract(epoch from now())::bigint", "extract(epoch from now())::bigint", CompletionKind.Value, "now, Unix seconds", 90));
        }
        return items;
    }

    /// <summary>Integer columns that probably hold Unix time (created_at, ts, epoch, expires…), not ids or counts.</summary>
    public static bool LooksLikeTime(string column) =>
        System.Text.RegularExpressions.Regex.IsMatch(column, @"(^|_)(ts|time|timestamp|epoch|date|at|on|created|updated|modified|expires?|start|end)(_|$)|time|epoch|stamp",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public static CompletionResult Complete(string text, int caret, SchemaCache? cache, bool uppercaseKeywords = true)
    {
        caret = Math.Clamp(caret, 0, text.Length);
        var stmt = SqlSplitter.AtCaret(text, caret);
        int stmtStart = stmt?.Start ?? 0;
        if (stmt != null && caret < stmt.Value.Start) stmtStart = caret;
        int stmtEnd = stmt != null && caret <= stmt.Value.End ? stmt.Value.End : text.Length;
        var full = text[stmtStart..Math.Max(stmtStart, stmtEnd)];
        var before = text[stmtStart..caret];

        // Word being typed.
        int ws = caret;
        while (ws > stmtStart && (char.IsLetterOrDigit(text[ws - 1]) || text[ws - 1] == '_' || text[ws - 1] == '$')) ws--;
        bool quotedPrefix = ws > stmtStart && text[ws - 1] == '"';
        if (quotedPrefix) ws--;
        var prefix = text[ws..caret].TrimStart('"');

        // Qualifier: "a." or "schema.table."
        string? qualifier = null, qualifier2 = null;
        if (ws > stmtStart && text[ws - 1] == '.')
        {
            qualifier = ReadIdentBackward(text, ws - 1, stmtStart, out var qStart);
            if (qStart > stmtStart && text[qStart - 1] == '.')
                qualifier2 = ReadIdentBackward(text, qStart - 1, stmtStart, out _);
        }

        var items = new List<CompletionItem>();
        var tokens = SqlLexer.Tokenize(before);
        // Drop the token being typed.
        if (tokens.Count > 0 && tokens[^1].End == before.Length && prefix.Length > 0) tokens.RemoveAt(tokens.Count - 1);
        var refs = cache != null ? ParseTableRefs(full, cache) : new List<TableRef>();

        if (qualifier != null)
        {
            if (tokens.Count > 0 && tokens[^1].Text == ".") tokens.RemoveAt(tokens.Count - 1);
            if (tokens.Count > 0) tokens.RemoveAt(tokens.Count - 1);
            if (qualifier2 != null && cache != null)
            {
                var rel = cache.Find(qualifier2, qualifier);
                if (rel != null) AddColumns(items, rel, null, 90);
            }
            else if (cache != null)
            {
                var r = refs.FirstOrDefault(x => string.Equals(x.Handle, qualifier, StringComparison.OrdinalIgnoreCase));
                if (r?.Relation != null) AddColumns(items, r.Relation, null, 90);
                else
                {
                    var rel = cache.Find(null, qualifier);
                    if (rel != null && LastKeyword(tokens) is not ("FROM" or "JOIN")) AddColumns(items, rel, null, 80);
                }
                var schema = cache.Schemas.FirstOrDefault(s => string.Equals(s, qualifier, StringComparison.OrdinalIgnoreCase));
                if (schema != null)
                {
                    foreach (var rel in cache.Relations.Where(x => x.Schema == schema)) items.Add(RelItem(rel, false, 85));
                    foreach (var f in cache.Functions.Where(x => x.Schema == schema)) items.Add(FuncItem(f, false, 70));
                }
            }
            return Finish(ws + (quotedPrefix ? 0 : 0), caret - ws, prefix, items);
        }

        var last = LastKeyword(tokens);
        var lastTok = tokens.Count > 0 ? tokens[^1] : default;

        // created_at = |  → now(), intervals, a calendar, Unix time conversion
        if (ValueContextAt(text, caret, cache) is { } valueCtx) items.AddRange(ValueSuggestions(valueCtx));

        if (cache != null && lastTok.Kind == TokenKind.Operator && lastTok.Text == "::")
        {
            foreach (var t in cache.Types) items.Add(new CompletionItem(t, t, CompletionKind.Type, "type", 90));
            return Finish(ws, caret - ws, prefix, items);
        }

        bool relationContext = last != null && RelationKeywords.Contains(last) && (lastTok.Is(last) || lastTok.Text == "," && InFromList(tokens));
        if (lastTok.Is("JOIN")) relationContext = true;

        if (cache != null && relationContext)
        {
            if (string.Equals(last, "JOIN", StringComparison.OrdinalIgnoreCase))
                AddJoinSuggestions(items, refs, cache);
            foreach (var rel in cache.Relations)
                items.Add(RelItem(rel, !cache.IsVisible(rel), rel.Schema == "pg_catalog" ? 40 : 80));
            foreach (var s in cache.Schemas) items.Add(new CompletionItem(s, Ident.Quote(s), CompletionKind.Schema, "schema", 60));
            return Finish(ws, caret - ws, prefix, items);
        }

        if (cache != null && (lastTok.Is("ON") || (lastTok.Is("AND") && last == "ON")))
        {
            AddJoinConditions(items, refs, cache);
        }

        // INSERT INTO t ( | → columns of t
        if (cache != null && InsertColumnList(tokens, refs) is { } insertRel)
        {
            AddColumns(items, insertRel, null, 95);
            return Finish(ws, caret - ws, prefix, items);
        }

        if (cache != null)
        {
            bool ambiguous = refs.Count > 1;
            foreach (var r in refs.Where(r => r.Relation != null))
            {
                AddColumns(items, r.Relation!, ambiguous ? r.Handle : null, 85);
                items.Add(new CompletionItem(r.Handle, Ident.Quote(r.Handle), CompletionKind.Alias, r.Relation!.Name, 75));
            }
            foreach (var f in cache.Functions.Where(f => f.Schema == "pg_catalog" || cache.SearchPath.Contains(f.Schema)).GroupBy(f => f.Name).Select(g => g.First()))
                items.Add(FuncItem(f, false, f.Schema == "pg_catalog" ? 45 : 65));
            if (refs.Count == 0 && prefix.Length > 0)
                foreach (var rel in cache.Relations.Where(r => cache.IsVisible(r))) items.Add(RelItem(rel, false, 40));
        }
        foreach (var k in Keywords)
            items.Add(new CompletionItem(uppercaseKeywords ? k : k.ToLowerInvariant(), uppercaseKeywords ? k : k.ToLowerInvariant(), CompletionKind.Keyword, "keyword", 30));
        return Finish(ws, caret - ws, prefix, items);
    }

    private static CompletionResult Finish(int start, int length, string prefix, List<CompletionItem> items)
    {
        IEnumerable<CompletionItem> filtered = items;
        if (prefix.Length > 0)
        {
            filtered = items
                .Select(i => (i, score: Score(i.Label, prefix)))
                .Where(x => x.score > 0)
                .OrderByDescending(x => x.score)
                .ThenByDescending(x => x.i.Priority)
                .ThenBy(x => x.i.Label.Length)
                .Select(x => x.i);
        }
        else filtered = items.OrderByDescending(i => i.Priority).ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase);
        var list = filtered.DistinctBy(i => (i.Label, i.Kind, i.Detail)).Take(400).ToList();
        return new CompletionResult(start, length, list);
    }

    /// <summary>Prefix match beats word-start match beats subsequence match.</summary>
    public static int Score(string label, string prefix)
    {
        if (label.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return label.Length == prefix.Length ? 1000 : 900;
        var idx = label.IndexOf("_" + prefix, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) return 600;
        if (label.Contains(prefix, StringComparison.OrdinalIgnoreCase)) return 400;
        int pi = 0;
        foreach (var ch in label)
            if (pi < prefix.Length && char.ToLowerInvariant(ch) == char.ToLowerInvariant(prefix[pi])) pi++;
        return pi == prefix.Length && prefix.Length >= 2 ? 200 : 0;
    }

    private static CompletionItem RelItem(CachedRelation rel, bool qualify, int priority)
    {
        var insert = qualify ? Ident.Qualified(rel.Schema, rel.Name) : Ident.Quote(rel.Name);
        return new CompletionItem(rel.Name, insert, rel.Kind is 'v' or 'm' ? CompletionKind.View : CompletionKind.Table, $"{rel.KindName} · {rel.Schema}", priority)
        {
            Description = rel.Comment,
        };
    }

    private static CompletionItem FuncItem(CachedFunction f, bool qualify, int priority) =>
        new(f.Name, (qualify ? Ident.Quote(f.Schema) + "." : "") + Ident.Quote(f.Name) + "(", CompletionKind.Function, $"({f.Args}) → {f.Result}", priority);

    private static void AddColumns(List<CompletionItem> items, CachedRelation rel, string? qualifyWith, int priority)
    {
        foreach (var c in rel.Columns)
        {
            var insert = qualifyWith != null ? Ident.Quote(qualifyWith) + "." + Ident.Quote(c.Name) : Ident.Quote(c.Name);
            items.Add(new CompletionItem(c.Name, insert, CompletionKind.Column, $"{c.Type} · {rel.Name}", priority));
        }
    }

    private static void AddJoinSuggestions(List<CompletionItem> items, List<TableRef> refs, SchemaCache cache)
    {
        foreach (var r in refs.Where(r => r.Relation != null))
        {
            var from = r.Relation!;
            foreach (var fk in cache.ForeignKeys)
            {
                CachedRelation? other = null;
                string cond;
                if (fk.FromTable == from.Oid && (other = cache.ByOid(fk.ToTable)) != null)
                {
                    var alias = MakeAlias(other.Name, refs);
                    cond = string.Join(" AND ", fk.FromColumns.Zip(fk.ToColumns, (a, b) => $"{alias}.{Ident.Quote(b)} = {Ident.Quote(r.Handle)}.{Ident.Quote(a)}"));
                    items.Add(new CompletionItem($"{other.Name} {alias} ON {cond}", $"{Ident.Quote(other.Name)} {alias} ON {cond}", CompletionKind.Join, "join via " + fk.ConstraintName, 100));
                }
                else if (fk.ToTable == from.Oid && (other = cache.ByOid(fk.FromTable)) != null)
                {
                    var alias = MakeAlias(other.Name, refs);
                    cond = string.Join(" AND ", fk.FromColumns.Zip(fk.ToColumns, (a, b) => $"{alias}.{Ident.Quote(a)} = {Ident.Quote(r.Handle)}.{Ident.Quote(b)}"));
                    items.Add(new CompletionItem($"{other.Name} {alias} ON {cond}", $"{Ident.Quote(other.Name)} {alias} ON {cond}", CompletionKind.Join, "join via " + fk.ConstraintName, 100));
                }
            }
        }
    }

    private static void AddJoinConditions(List<CompletionItem> items, List<TableRef> refs, SchemaCache cache)
    {
        for (int i = 0; i < refs.Count; i++)
            for (int j = 0; j < refs.Count; j++)
            {
                if (i == j || refs[i].Relation == null || refs[j].Relation == null) continue;
                foreach (var fk in cache.ForeignKeys.Where(f => f.FromTable == refs[i].Relation!.Oid && f.ToTable == refs[j].Relation!.Oid))
                {
                    var cond = string.Join(" AND ", fk.FromColumns.Zip(fk.ToColumns, (a, b) => $"{Ident.Quote(refs[i].Handle)}.{Ident.Quote(a)} = {Ident.Quote(refs[j].Handle)}.{Ident.Quote(b)}"));
                    items.Add(new CompletionItem(cond, cond, CompletionKind.Join, fk.ConstraintName, 100));
                }
            }
    }

    private static string MakeAlias(string name, List<TableRef> refs)
    {
        var parts = name.Split('_', StringSplitOptions.RemoveEmptyEntries);
        var a = string.Concat(parts.Select(p => p[0]).Where(ch => char.IsLetterOrDigit(ch))).ToLowerInvariant();
        if (a.Length == 0 || !char.IsLetter(a[0])) a = "t" + a; // "2fa_tokens" -> t2t: an alias cannot start with a digit
        var used = refs.Select(r => r.Handle).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidate = a;
        int n = 1;
        while (used.Contains(candidate) || Ident.IsReserved(candidate)) candidate = a + (n++);
        return candidate;
    }

    private static string? LastKeyword(List<SqlToken> tokens)
    {
        int depth = 0;
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var t = tokens[i];
            if (t.Text == ")") depth++;
            else if (t.Text == "(") { if (depth == 0) return "("; depth--; }
            else if (depth == 0 && t.Kind == TokenKind.Word)
            {
                var u = t.Upper;
                if (RelationKeywords.Contains(u) || ClauseEnd.Contains(u) || u is "AND" or "OR") return u;
            }
        }
        return null;
    }

    private static bool InFromList(List<SqlToken> tokens)
    {
        int depth = 0;
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var t = tokens[i];
            if (t.Text == ")") depth++;
            else if (t.Text == "(") { if (depth == 0) return false; depth--; }
            else if (depth == 0 && t.Kind == TokenKind.Word)
            {
                if (t.Is("FROM")) return true;
                if (ClauseEnd.Contains(t.Text)) return false;
            }
        }
        return false;
    }

    private static CachedRelation? InsertColumnList(List<SqlToken> tokens, List<TableRef> refs)
    {
        // ... INSERT INTO name ( col, col, |
        int depth = 0;
        for (int i = tokens.Count - 1; i >= 0; i--)
        {
            var t = tokens[i];
            if (t.Text == ")") return null;
            if (t.Text == "(")
            {
                if (depth > 0) { depth--; continue; }
                int k = i - 1;
                if (k >= 0 && tokens[k].Kind is TokenKind.Word or TokenKind.QuotedIdent)
                {
                    int j = k;
                    while (j - 2 >= 0 && tokens[j - 1].Text == ".") j -= 2;
                    if (j - 1 >= 0 && tokens[j - 1].Is("INTO"))
                        return refs.FirstOrDefault(r => string.Equals(r.Name, SqlLexer.Unquote(tokens[k]), StringComparison.OrdinalIgnoreCase))?.Relation;
                }
                return null;
            }
        }
        return null;
    }

    /// <summary>Finds FROM/JOIN/UPDATE/INTO targets and their aliases in one statement.</summary>
    public static List<TableRef> ParseTableRefs(string statement, SchemaCache? cache)
    {
        var tokens = SqlLexer.Tokenize(statement);
        var refs = new List<TableRef>();
        var ctes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Is("WITH") || (tokens[i].Text == "," && i + 2 < tokens.Count && tokens[i + 2].Is("AS") && tokens[i + 1].Kind is TokenKind.Word or TokenKind.QuotedIdent))
            {
                int k = i + 1;
                if (k < tokens.Count && tokens[k].Is("RECURSIVE")) k++;
                if (k + 1 < tokens.Count && tokens[k + 1].Is("AS")) ctes.Add(SqlLexer.Unquote(tokens[k]));
            }
        }
        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            if (t.Kind != TokenKind.Word || !RelationKeywords.Contains(t.Text)) continue;
            if (t.Is("USING") && !(i > 0 && refs.Count > 0)) continue;
            int j = i + 1;
            while (j < tokens.Count)
            {
                if (j < tokens.Count && (tokens[j].Is("ONLY") || tokens[j].Is("LATERAL"))) j++;
                if (j >= tokens.Count) break;
                if (tokens[j].Text == "(")
                {
                    // sub-select: skip to matching paren, then alias
                    int depth = 0;
                    while (j < tokens.Count)
                    {
                        if (tokens[j].Text == "(") depth++;
                        else if (tokens[j].Text == ")") { depth--; if (depth == 0) { j++; break; } }
                        j++;
                    }
                    if (j < tokens.Count && tokens[j].Is("AS")) j++;
                    if (j < tokens.Count && tokens[j].Kind is TokenKind.Word or TokenKind.QuotedIdent && !ClauseEnd.Contains(tokens[j].Text))
                    {
                        refs.Add(new TableRef(null, SqlLexer.Unquote(tokens[j]), SqlLexer.Unquote(tokens[j]), null));
                        j++;
                    }
                }
                else if (tokens[j].Kind is TokenKind.Word or TokenKind.QuotedIdent && !ClauseEnd.Contains(tokens[j].Text))
                {
                    string? schema = null;
                    string name = SqlLexer.Unquote(tokens[j]);
                    j++;
                    if (j + 1 < tokens.Count && tokens[j].Text == "." && tokens[j + 1].Kind is TokenKind.Word or TokenKind.QuotedIdent)
                    {
                        schema = name;
                        name = SqlLexer.Unquote(tokens[j + 1]);
                        j += 2;
                    }
                    bool isFunction = false;
                    if (j < tokens.Count && tokens[j].Text == "(" && (t.Is("FROM") || t.Is("JOIN")))
                    {
                        // function in FROM: skip its arguments, then WITH ORDINALITY
                        isFunction = true;
                        j = SkipParens(tokens, j);
                        if (j + 1 < tokens.Count && tokens[j].Is("WITH") && tokens[j + 1].Is("ORDINALITY")) j += 2;
                    }
                    string? alias = null;
                    if (j < tokens.Count && tokens[j].Is("AS")) j++;
                    if (j < tokens.Count && tokens[j].Kind is TokenKind.Word or TokenKind.QuotedIdent && !ClauseEnd.Contains(tokens[j].Text) && !RelationKeywords.Contains(tokens[j].Text))
                    {
                        alias = SqlLexer.Unquote(tokens[j]);
                        j++;
                        if (j < tokens.Count && tokens[j].Text == "(") j = SkipParens(tokens, j); // column alias list: f(x) AS g(a, b)
                    }
                    var rel = isFunction || ctes.Contains(name) ? null : cache?.Find(schema, name);
                    refs.Add(new TableRef(schema, name, alias, rel));
                }
                else break;
                if (j < tokens.Count && tokens[j].Text == "," && t.Is("FROM")) { j++; continue; }
                break;
            }
        }
        return refs;
    }

    /// <summary>Index just past the ')' matching the '(' at <paramref name="open"/> (or the end of the tokens).</summary>
    private static int SkipParens(List<SqlToken> tokens, int open)
    {
        int depth = 0;
        for (int j = open; j < tokens.Count; j++)
        {
            if (tokens[j].Text == "(") depth++;
            else if (tokens[j].Text == ")" && --depth == 0) return j + 1;
        }
        return tokens.Count;
    }

    private static string ReadIdentBackward(string text, int dotPos, int min, out int start)
    {
        int e = dotPos;
        int s = e;
        if (s > min && text[s - 1] == '"')
        {
            s--;
            int q = text.LastIndexOf('"', s - 1);
            if (q >= min) { start = q; return text[(q + 1)..s].Replace("\"\"", "\""); }
        }
        while (s > min && (char.IsLetterOrDigit(text[s - 1]) || text[s - 1] == '_' || text[s - 1] == '$')) s--;
        start = s;
        return text[s..e];
    }
}
