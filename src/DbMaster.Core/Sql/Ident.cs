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
        while (body.Contains(tag)) tag = "$q" + (n++ == 0 ? "" : n.ToString()) + "$";
        return tag + body + tag;
    }

    public static bool IsReserved(string word) => Reserved.Contains(word.ToLowerInvariant());
}
