namespace DbMaster.Core.Sql;

public readonly record struct SqlStatement(string Text, int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>
/// Splits a script into statements the way PostgreSQL's lexer sees them: respects single quotes (incl. E'' escapes),
/// double-quoted identifiers, dollar quotes, line and nested block comments, and SQL-standard BEGIN ATOMIC ... END bodies.
/// </summary>
public static class SqlSplitter
{
    public static List<SqlStatement> Split(string sql)
    {
        var result = new List<SqlStatement>();
        int i = 0, n = sql.Length;
        bool atomic = false;
        int caseDepth = 0;
        string? prevWord = null;
        bool hasContent = false;
        int contentStart = -1;

        void Emit(int endExclusive)
        {
            if (hasContent)
            {
                int s = contentStart;
                int e = endExclusive;
                while (e > s && char.IsWhiteSpace(sql[e - 1])) e--;
                result.Add(new SqlStatement(sql[s..e], s, e - s));
            }
            hasContent = false;
            contentStart = -1;
            atomic = false;
            caseDepth = 0;
            prevWord = null;
        }

        while (i < n)
        {
            char c = sql[i];

            // Line comment
            if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                int ls = i;
                while (i < n && sql[i] != '\n') i++;
                if (hasContent) { /* keep inside statement */ }
                else if (contentStart < 0) { /* leading comment: attach to next statement */ MarkCommentStart(ref contentStart, ls); }
                continue;
            }
            // Block comment (nested)
            if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                int bs = i;
                int depth = 1;
                i += 2;
                while (i < n && depth > 0)
                {
                    if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') { depth++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/') { depth--; i += 2; }
                    else i++;
                }
                if (!hasContent && contentStart < 0) MarkCommentStart(ref contentStart, bs);
                continue;
            }
            if (char.IsWhiteSpace(c)) { i++; continue; }

            if (!hasContent)
            {
                hasContent = true;
                if (contentStart < 0) contentStart = i;
            }

            if (c == '\'')
            {
                bool escape = i > 0 && (sql[i - 1] == 'E' || sql[i - 1] == 'e') && (i < 2 || !IsIdentChar(sql[i - 2]));
                i++;
                while (i < n)
                {
                    if (escape && sql[i] == '\\') { i += 2; continue; }
                    if (sql[i] == '\'')
                    {
                        if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                prevWord = null;
                continue;
            }
            if (c == '"')
            {
                i++;
                while (i < n)
                {
                    if (sql[i] == '"')
                    {
                        if (i + 1 < n && sql[i + 1] == '"') { i += 2; continue; }
                        i++;
                        break;
                    }
                    i++;
                }
                prevWord = null;
                continue;
            }
            if (c == '$' && (i == 0 || !IsIdentChar(sql[i - 1])))
            {
                int j = i + 1;
                if (j < n && (char.IsLetter(sql[j]) || sql[j] == '_' || sql[j] == '$'))
                {
                    while (j < n && sql[j] != '$' && IsIdentChar(sql[j])) j++;
                    if (j < n && sql[j] == '$')
                    {
                        var tag = sql.Substring(i, j - i + 1);
                        int close = sql.IndexOf(tag, j + 1, StringComparison.Ordinal);
                        i = close < 0 ? n : close + tag.Length;
                        prevWord = null;
                        continue;
                    }
                }
            }
            if (char.IsLetter(c) || c == '_')
            {
                int ws = i;
                while (i < n && IsIdentChar(sql[i])) i++;
                var word = sql[ws..i].ToUpperInvariant();
                if (word == "ATOMIC" && prevWord == "BEGIN") atomic = true;
                else if (atomic && word == "CASE") caseDepth++;
                else if (atomic && word == "END")
                {
                    if (caseDepth > 0) caseDepth--; else atomic = false;
                }
                prevWord = word;
                continue;
            }
            if (c == ';' && !atomic)
            {
                Emit(i + 1);
                i++;
                continue;
            }
            prevWord = null;
            i++;
        }
        Emit(n);
        return result;
    }

    private static void MarkCommentStart(ref int contentStart, int pos)
    {
        // Comments directly preceding a statement are kept with it (useful for history), but a script that
        // contains only comments produces no statements.
        contentStart = pos;
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c == '_' || c == '$';

    /// <summary>The statement containing the caret, or the closest one before it.</summary>
    public static SqlStatement? AtCaret(string sql, int caret)
    {
        var all = Split(sql);
        if (all.Count == 0) return null;
        SqlStatement? best = null;
        foreach (var s in all)
        {
            if (caret >= s.Start && caret <= s.End + 1) return s;
            if (s.Start <= caret) best = s;
        }
        return best ?? all[0];
    }

    /// <summary>Strips leading comments and whitespace (used for classifying a statement).</summary>
    public static string StripLeadingComments(string sql)
    {
        int i = 0;
        while (i < sql.Length)
        {
            if (char.IsWhiteSpace(sql[i])) { i++; continue; }
            if (sql[i] == '-' && i + 1 < sql.Length && sql[i + 1] == '-') { while (i < sql.Length && sql[i] != '\n') i++; continue; }
            if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*')
            {
                int d = 1; i += 2;
                while (i < sql.Length && d > 0)
                {
                    if (sql[i] == '/' && i + 1 < sql.Length && sql[i + 1] == '*') { d++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < sql.Length && sql[i + 1] == '/') { d--; i += 2; }
                    else i++;
                }
                continue;
            }
            break;
        }
        return sql[i..];
    }
}
