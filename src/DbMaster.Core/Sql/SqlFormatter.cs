using System.Text;

namespace DbMaster.Core.Sql;

public sealed class SqlFormatOptions
{
    public bool UppercaseKeywords { get; set; } = true;
    public int IndentSize { get; set; } = 4;
    public bool CommaFirst { get; set; }
}

/// <summary>
/// A pragmatic, token-based SQL formatter: puts major clauses on their own lines, indents select lists,
/// joins, conditions and sub-queries, and normalises keyword case. String, dollar-quoted and comment contents are untouched.
/// </summary>
public static class SqlFormatter
{
    private static readonly HashSet<string> Keywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "select","from","where","and","or","not","in","is","null","as","on","join","left","right","full","inner","outer","cross",
        "natural","lateral","group","by","order","having","limit","offset","union","all","intersect","except","distinct","case",
        "when","then","else","end","insert","into","values","update","set","delete","returning","create","table","view","index",
        "alter","drop","add","column","constraint","primary","key","foreign","references","unique","check","default","with",
        "recursive","asc","desc","nulls","first","last","like","ilike","between","exists","any","some","true","false","cascade",
        "restrict","if","only","using","over","partition","window","filter","within","fetch","next","rows","row","do","nothing",
        "conflict","begin","commit","rollback","grant","revoke","to","schema","function","procedure","returns","language",
        "trigger","for","each","execute","materialized","sequence","type","domain","extension","database","role","user","cast",
        "collate","similar","escape","interval","current_date","current_timestamp","current_user","array","merge","matched",
    };

    private static readonly string[][] ClauseStarters =
    {
        new[]{"select"}, new[]{"from"}, new[]{"where"}, new[]{"group","by"}, new[]{"order","by"}, new[]{"having"},
        new[]{"limit"}, new[]{"offset"}, new[]{"union"}, new[]{"intersect"}, new[]{"except"}, new[]{"values"},
        new[]{"set"}, new[]{"returning"}, new[]{"insert","into"}, new[]{"update"}, new[]{"delete","from"}, new[]{"window"},
        new[]{"on","conflict"}, new[]{"fetch"}, new[]{"with"},
    };

    private static readonly HashSet<string> JoinWords = new(StringComparer.OrdinalIgnoreCase) { "join", "left", "right", "full", "inner", "cross", "natural" };

    public static string Format(string sql, SqlFormatOptions? options = null)
    {
        options ??= new SqlFormatOptions();
        var statements = SqlSplitter.Split(sql);
        if (statements.Count == 0) return sql;
        var sb = new StringBuilder();
        for (int k = 0; k < statements.Count; k++)
        {
            if (k > 0) sb.Append("\n\n");
            var text = statements[k].Text;
            var body = text.TrimEnd().EndsWith(';') ? text.TrimEnd()[..^1] : text;
            // Do not reformat function bodies and other DDL with dollar quotes: just keep them as written.
            var info = StatementClassifier.Classify(body);
            if (info.Kind is StatementKind.Ddl or StatementKind.Utility or StatementKind.Transaction && !body.TrimStart().StartsWith("create view", StringComparison.OrdinalIgnoreCase)
                && !body.TrimStart().StartsWith("create or replace view", StringComparison.OrdinalIgnoreCase))
            {
                AppendTerminated(sb, CaseOnly(body, options));
                continue;
            }
            AppendTerminated(sb, FormatOne(body, options).TrimEnd());
        }
        // comments after the last statement are not part of any statement; keep them
        var tail = sql[statements[^1].End..].Trim();
        if (tail.Length > 0) sb.Append('\n').Append(tail);
        return sb.ToString();
    }

    /// <summary>Appends the statement and its ';' — on a new line when the text ends in a line comment, so the ';' is not commented out.</summary>
    private static void AppendTerminated(StringBuilder sb, string text)
    {
        var last = SqlLexer.Tokenize(text, includeTrivia: true).LastOrDefault(t => t.Kind != TokenKind.Whitespace);
        bool endsInLineComment = last.Kind == TokenKind.Comment && last.Text.StartsWith("--", StringComparison.Ordinal);
        sb.Append(text).Append(endsInLineComment ? "\n;" : ";");
    }

    private static string CaseOnly(string sql, SqlFormatOptions o)
    {
        var tokens = SqlLexer.Tokenize(sql, includeTrivia: true);
        var sb = new StringBuilder();
        foreach (var t in tokens)
            sb.Append(t.Kind == TokenKind.Word && Keywords.Contains(t.Text) ? (o.UppercaseKeywords ? t.Upper : t.Text.ToLowerInvariant()) : t.Text);
        return sb.ToString();
    }

    private static string FormatOne(string sql, SqlFormatOptions o)
    {
        var tokens = SqlLexer.Tokenize(sql, includeTrivia: true).Where(t => t.Kind != TokenKind.Whitespace).ToList();
        var sb = new StringBuilder();
        var indentStack = new Stack<int>();
        int baseIndent = 0;
        int clauseIndent = 0;
        bool lineStart = true;
        string? currentClause = null;
        int parenDepthInClause = 0;
        var parenIsSubquery = new Stack<bool>();
        int caseDepth = 0;

        string Ind(int level) => new(' ', Math.Max(0, level) * o.IndentSize);

        void NewLine(int level)
        {
            while (sb.Length > 0 && sb[^1] == ' ') sb.Length--;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(Ind(level));
            lineStart = true;
        }

        void Write(string s, bool spaceBefore = true)
        {
            if (!lineStart && spaceBefore && sb.Length > 0 && sb[^1] != ' ' && sb[^1] != '(' && sb[^1] != '\n') sb.Append(' ');
            sb.Append(s);
            lineStart = false;
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            var t = tokens[i];
            string text = t.Kind == TokenKind.Word && Keywords.Contains(t.Text) ? (o.UppercaseKeywords ? t.Upper : t.Text.ToLowerInvariant()) : t.Text;

            if (t.Kind == TokenKind.Comment)
            {
                if (t.Text.StartsWith("--")) { Write(t.Text); NewLine(baseIndent + (currentClause != null ? 1 : 0)); }
                else Write(t.Text);
                continue;
            }

            if (t.Kind == TokenKind.Word && caseDepth == 0)
            {
                var starter = MatchClause(tokens, i);
                if (starter != null && parenDepthInClause == 0)
                {
                    var words = new List<string>();
                    for (int w = 0; w < starter.Length; w++)
                    {
                        var tw = tokens[i + w];
                        words.Add(o.UppercaseKeywords ? tw.Upper : tw.Text.ToLowerInvariant());
                    }
                    i += starter.Length - 1;
                    currentClause = string.Join(' ', starter);
                    if (sb.Length > 0) NewLine(baseIndent);
                    Write(string.Join(' ', words));
                    // UNION ALL / UNION DISTINCT
                    if (currentClause is "union" or "intersect" or "except" && i + 1 < tokens.Count && (tokens[i + 1].Is("all") || tokens[i + 1].Is("distinct")))
                    {
                        i++;
                        Write(o.UppercaseKeywords ? tokens[i].Upper : tokens[i].Text.ToLowerInvariant());
                        continue;
                    }
                    if (currentClause is "select" && i + 1 < tokens.Count && tokens[i + 1].Is("distinct"))
                    {
                        i++;
                        Write(o.UppercaseKeywords ? "DISTINCT" : "distinct");
                    }
                    if (currentClause is "select" or "group by" or "order by" or "set" or "returning" or "from" or "where" or "having" or "values" or "with")
                    {
                        clauseIndent = baseIndent + 1;
                        NewLine(clauseIndent);
                    }
                    else clauseIndent = baseIndent + 1;
                    continue;
                }
                if (parenDepthInClause == 0 && JoinWords.Contains(t.Text) && currentClause == "from")
                {
                    NewLine(baseIndent + 1);
                    Write(text);
                    while (i + 1 < tokens.Count && (JoinWords.Contains(tokens[i + 1].Text) || tokens[i + 1].Is("outer")))
                    {
                        i++;
                        Write(o.UppercaseKeywords ? tokens[i].Upper : tokens[i].Text.ToLowerInvariant());
                    }
                    continue;
                }
                if (parenDepthInClause == 0 && (t.Is("and") || t.Is("or")) && currentClause is "where" or "having" && !IsBetweenAnd(tokens, i))
                {
                    NewLine(clauseIndent);
                    Write(text);
                    continue;
                }
                if (parenDepthInClause == 0 && t.Is("on") && currentClause == "from")
                {
                    NewLine(baseIndent + 2);
                    Write(text);
                    continue;
                }
            }
            if (t.Is("case")) caseDepth++;
            if (t.Is("end") && caseDepth > 0) caseDepth--;

            if (t.Kind == TokenKind.Punct)
            {
                switch (t.Text)
                {
                    case "(":
                    {
                        bool sub = i + 1 < tokens.Count && (tokens[i + 1].Is("select") || tokens[i + 1].Is("with") || tokens[i + 1].Is("values"));
                        bool fn = i > 0 && (tokens[i - 1].Kind is TokenKind.Word or TokenKind.QuotedIdent) && !Keywords.Contains(tokens[i - 1].Text);
                        Write("(", spaceBefore: !fn);
                        parenIsSubquery.Push(sub);
                        if (sub)
                        {
                            indentStack.Push(baseIndent);
                            indentStack.Push(parenDepthInClause);
                            indentStack.Push(clauseIndent);
                            baseIndent = clauseIndent + 1;
                            parenDepthInClause = 0;
                            currentClause = null;
                            NewLine(baseIndent);
                            lineStart = true;
                            sb.Length -= 0;
                        }
                        else parenDepthInClause++;
                        continue;
                    }
                    case ")":
                    {
                        bool sub = parenIsSubquery.Count > 0 && parenIsSubquery.Pop();
                        if (sub && indentStack.Count >= 3)
                        {
                            clauseIndent = indentStack.Pop();
                            parenDepthInClause = indentStack.Pop();
                            baseIndent = indentStack.Pop();
                            NewLine(clauseIndent);
                            sb.Append(')');
                            lineStart = false;
                            currentClause = "from";
                        }
                        else
                        {
                            parenDepthInClause = Math.Max(0, parenDepthInClause - 1);
                            sb.Append(')');
                            lineStart = false;
                        }
                        continue;
                    }
                    case ",":
                        sb.Append(',');
                        lineStart = false;
                        if (parenDepthInClause == 0 && currentClause is "select" or "group by" or "order by" or "set" or "returning" or "values" or "with")
                            NewLine(clauseIndent);
                        continue;
                    case ".":
                        sb.Append('.');
                        lineStart = true; // no space after dot
                        continue;
                    case "[": case "]":
                        sb.Append(t.Text);
                        lineStart = t.Text == "[";
                        continue;
                }
            }
            if (t.Kind == TokenKind.Operator && t.Text == "::")
            {
                sb.Append("::");
                lineStart = true;
                continue;
            }
            bool afterDot = sb.Length > 0 && (sb[^1] == '.' || sb[^1] == ':' && sb.Length > 1 && sb[^2] == ':');
            Write(text, spaceBefore: !afterDot);
        }
        return sb.ToString();
    }

    private static bool IsBetweenAnd(List<SqlToken> tokens, int i)
    {
        if (!tokens[i].Is("and")) return false;
        for (int k = i - 1; k >= 0 && k >= i - 6; k--)
        {
            if (tokens[k].Is("between")) return true;
            if (tokens[k].Is("and") || tokens[k].Is("or")) return false;
        }
        return false;
    }

    private static string[]? MatchClause(List<SqlToken> tokens, int i)
    {
        foreach (var c in ClauseStarters)
        {
            if (i + c.Length > tokens.Count) continue;
            bool ok = true;
            for (int k = 0; k < c.Length; k++)
                if (!tokens[i + k].Is(c[k])) { ok = false; break; }
            if (ok)
            {
                // "ON CONFLICT" only; plain "ON" is handled elsewhere. "SET" only directly after UPDATE target.
                return c;
            }
        }
        return null;
    }
}
