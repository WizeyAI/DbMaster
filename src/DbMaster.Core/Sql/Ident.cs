using System.Text;
using System.Text.RegularExpressions;

namespace DbMaster.Core.Sql;

/// <summary>Identifier and literal quoting that matches PostgreSQL's quote_ident / quote_literal.</summary>
public static partial class Ident
{
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        "all","analyse","analyze","and","any","array","as","asc","asymmetric","authorization","binary","both","case","cast",
        "check","collate","collation","column","concurrently","constraint","create","cross","current_catalog","current_date",
        "current_role","current_schema","current_time","current_timestamp","current_user","default","deferrable","desc",
        "distinct","do","else","end","except","false","fetch","for","foreign","freeze","from","full","grant","group","having",
        "ilike","in","initially","inner","intersect","into","is","isnull","join","lateral","leading","left","like","limit",
        "localtime","localtimestamp","natural","not","notnull","null","offset","on","only","or","order","outer","overlaps",
        "placing","primary","references","returning","right","select","session_user","similar","some","symmetric","system_user",
        "table","tablesample","then","to","trailing","true","union","unique","user","using","variadic","verbose","when","where",
        "window","with",
    };

    [GeneratedRegex("^[a-z_][a-z0-9_$]*$")]
    private static partial Regex SimpleIdent();

    public static string Quote(string name)
    {
        if (SimpleIdent().IsMatch(name) && !Reserved.Contains(name)) return name;
        return "\"" + name.Replace("\"", "\"\"") + "\"";
    }

    public static string Qualified(string? schema, string name) =>
        string.IsNullOrEmpty(schema) ? Quote(name) : Quote(schema) + "." + Quote(name);

    public static string Literal(string? value)
    {
        if (value == null) return "NULL";
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('\'');
        foreach (var ch in value)
        {
            if (ch == '\'') sb.Append('\'');
            sb.Append(ch);
        }
        sb.Append('\'');
        return sb.ToString();
    }

    /// <summary>Picks a dollar-quote tag that does not occur in the body.</summary>
    public static string DollarQuote(string body)
    {
        var tag = "$$";
        int n = 0;
        while (body.Contains(tag) || (tag == "$$" && body.EndsWith('$'))) tag = "$q" + (n++ == 0 ? "" : n.ToString()) + "$";
        return tag + body + tag;
    }

    public static bool IsReserved(string word) => Reserved.Contains(word.ToLowerInvariant());

    /// <summary>
    /// Splits "schema.name", "\"My Schema\".\"T\"" or "name" into its parts, honouring quotes (a quoted part keeps its case,
    /// an unquoted one is folded to lower case as PostgreSQL does). Returns false for malformed input.
    /// </summary>
    public static bool TryParseQualified(string text, out string? schema, out string name)
    {
        schema = null;
        name = "";
        var parts = new List<string>();
        int i = 0;
        text = text.Trim();
        while (i < text.Length)
        {
            if (text[i] == '"')
            {
                var sb = new System.Text.StringBuilder();
                i++;
                bool closed = false;
                while (i < text.Length)
                {
                    if (text[i] == '"') { if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; } i++; closed = true; break; }
                    sb.Append(text[i++]);
                }
                if (!closed) return false;
                parts.Add(sb.ToString());
            }
            else
            {
                int s = i;
                while (i < text.Length && text[i] != '.') i++;
                var p = text[s..i].Trim();
                if (p.Length == 0 || p.Contains('"')) return false;
                parts.Add(p.ToLowerInvariant());
            }
            if (i < text.Length) { if (text[i] != '.') return false; i++; if (i >= text.Length) return false; }
        }
        if (parts.Count is 0 or > 2) return false;
        if (parts.Count == 2) schema = parts[0];
        name = parts[^1];
        return name.Length > 0;
    }
}
