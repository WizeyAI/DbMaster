namespace DbMaster.Core.Sql;

public enum TokenKind { Word, QuotedIdent, String, Number, Operator, Punct, Comment, Whitespace, Param }

public readonly record struct SqlToken(TokenKind Kind, int Start, int Length, string Text)
{
    public int End => Start + Length;
    public string Upper => Text.ToUpperInvariant();
    public bool Is(string word) => Kind == TokenKind.Word && string.Equals(Text, word, StringComparison.OrdinalIgnoreCase);
}

public static class SqlLexer
{
    public static List<SqlToken> Tokenize(string sql, bool includeTrivia = false)
    {
        var list = new List<SqlToken>();
        int i = 0, n = sql.Length;
        void Add(TokenKind k, int s, int e)
        {
            if (!includeTrivia && (k == TokenKind.Whitespace || k == TokenKind.Comment)) return;
            list.Add(new SqlToken(k, s, e - s, sql[s..e]));
        }
        while (i < n)
        {
            char c = sql[i];
            int s = i;
            if (char.IsWhiteSpace(c))
            {
                while (i < n && char.IsWhiteSpace(sql[i])) i++;
                Add(TokenKind.Whitespace, s, i);
            }
            else if (c == '-' && i + 1 < n && sql[i + 1] == '-')
            {
                while (i < n && sql[i] != '\n') i++;
                Add(TokenKind.Comment, s, i);
            }
            else if (c == '/' && i + 1 < n && sql[i + 1] == '*')
            {
                int d = 1; i += 2;
                while (i < n && d > 0)
                {
                    if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') { d++; i += 2; }
                    else if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/') { d--; i += 2; }
                    else i++;
                }
                Add(TokenKind.Comment, s, i);
            }
            else if (c == '\'' || ((c == 'E' || c == 'e') && i + 1 < n && sql[i + 1] == '\''))
            {
                bool esc = c != '\'';
                if (esc) i++;
                i++;
                while (i < n)
                {
                    if (esc && sql[i] == '\\') { i += 2; continue; }
                    if (sql[i] == '\'') { if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; } i++; break; }
                    i++;
                }
                Add(TokenKind.String, s, Math.Min(i, n));
            }
            else if (c == '"')
            {
                i++;
                while (i < n) { if (sql[i] == '"') { if (i + 1 < n && sql[i + 1] == '"') { i += 2; continue; } i++; break; } i++; }
                Add(TokenKind.QuotedIdent, s, Math.Min(i, n));
            }
            else if (c == '$' && i + 1 < n && char.IsDigit(sql[i + 1]))
            {
                i++;
                while (i < n && char.IsDigit(sql[i])) i++;
                Add(TokenKind.Param, s, i);
            }
            else if (c == '$')
            {
                int j = i + 1;
                while (j < n && (char.IsLetterOrDigit(sql[j]) || sql[j] == '_')) j++;
                if (j < n && sql[j] == '$')
                {
                    var tag = sql.Substring(i, j - i + 1);
                    int close = sql.IndexOf(tag, j + 1, StringComparison.Ordinal);
                    i = close < 0 ? n : close + tag.Length;
                    Add(TokenKind.String, s, i);
                }
                else { i++; Add(TokenKind.Operator, s, i); }
            }
            else if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(sql[i + 1])))
            {
                while (i < n && (char.IsDigit(sql[i]) || sql[i] == '.' || sql[i] == '_')) i++;
                if (i < n && (sql[i] == 'e' || sql[i] == 'E') && i + 1 < n && (char.IsDigit(sql[i + 1]) || sql[i + 1] == '-' || sql[i + 1] == '+'))
                {
                    i += 2;
                    while (i < n && char.IsDigit(sql[i])) i++;
                }
                Add(TokenKind.Number, s, i);
            }
            else if (char.IsLetter(c) || c == '_')
            {
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '$')) i++;
                Add(TokenKind.Word, s, i);
            }
            else if (c == ':' && i + 1 < n && (char.IsLetter(sql[i + 1]) || sql[i + 1] == '_') && (i == 0 || sql[i - 1] != ':'))
            {
                i++;
                while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_')) i++;
                Add(TokenKind.Param, s, i);
            }
            else if ("(),;[].".IndexOf(c) >= 0)
            {
                i++;
                Add(TokenKind.Punct, s, i);
            }
            else
            {
                while (i < n && "+-*/<>=~!@#%^&|`?:".IndexOf(sql[i]) >= 0)
                {
                    if (sql[i] == '-' && i + 1 < n && sql[i + 1] == '-') break;
                    if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') break;
                    i++;
                }
                if (i == s) i++;
                Add(TokenKind.Operator, s, i);
            }
        }
        return list;
    }

    public static string Unquote(SqlToken t) =>
        t.Kind == TokenKind.QuotedIdent ? t.Text.Trim('"').Replace("\"\"", "\"") : t.Text.ToLowerInvariant();
}
