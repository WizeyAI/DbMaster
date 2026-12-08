using System.Globalization;
using System.Text;
using System.Text.Json;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Transfer;

/// <summary>Minimal column description shared by grid copy and file export.</summary>
public sealed record FormatColumn(string Name, string TypeName, uint TypeOid = 0)
{
    public bool IsNumeric => TypeOid is 20 or 21 or 23 or 26 or 700 or 701 or 1700 || TypeName is "bigint" or "integer" or "smallint" or "numeric" or "real" or "double precision";
    public bool IsBoolean => TypeOid == 16 || TypeName == "boolean";
    public bool IsJson => TypeOid is 114 or 3802 || TypeName is "json" or "jsonb";
}

public enum TextFormat { Tsv, Csv, Json, JsonLines, SqlInsert, Markdown, Html, Xml }

public static class TextFormats
{
    public static string Format(TextFormat f, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, bool headers = true, string? tableName = null, string nullText = "")
    {
        var sw = new StringWriter(CultureInfo.InvariantCulture);
        Write(sw, f, cols, rows, headers, tableName, nullText);
        return sw.ToString();
    }

    public static void Write(TextWriter w, TextFormat f, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, bool headers = true, string? tableName = null, string nullText = "", char csvDelimiter = ',')
    {
        switch (f)
        {
            case TextFormat.Tsv: WriteDelimited(w, cols, rows, '\t', headers, nullText, quoteAll: false); break;
            case TextFormat.Csv: WriteDelimited(w, cols, rows, csvDelimiter, headers, nullText, quoteAll: false); break;
            case TextFormat.Json: WriteJson(w, cols, rows, lines: false); break;
            case TextFormat.JsonLines: WriteJson(w, cols, rows, lines: true); break;
            case TextFormat.SqlInsert: WriteInserts(w, cols, rows, tableName ?? "table_name"); break;
            case TextFormat.Markdown: WriteMarkdown(w, cols, rows, nullText); break;
            case TextFormat.Html: WriteHtml(w, cols, rows); break;
            case TextFormat.Xml: WriteXml(w, cols, rows, tableName ?? "row"); break;
        }
    }

    public static string CsvField(string? v, char delimiter, string nullText)
    {
        if (v == null) return nullText;
        bool quote = v.IndexOf(delimiter) >= 0 || v.IndexOfAny(new[] { '"', '\n', '\r' }) >= 0 || (v.Length > 0 && (char.IsWhiteSpace(v[0]) || char.IsWhiteSpace(v[^1])));
        return quote ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    private static void WriteDelimited(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, char d, bool headers, string nullText, bool quoteAll)
    {
        if (headers) w.Write(string.Join(d, cols.Select(c => CsvField(c.Name, d, ""))) + "\n");
        foreach (var r in rows)
        {
            for (int i = 0; i < r.Length; i++)
            {
                if (i > 0) w.Write(d);
                w.Write(d == '\t' && r[i] != null && r[i]!.IndexOfAny(new[] { '\t', '\n', '\r', '"' }) < 0 ? r[i] : CsvField(r[i], d, nullText));
            }
            w.Write('\n');
        }
    }

    public static string JsonValue(FormatColumn c, string? v)
    {
        if (v == null) return "null";
        if (c.IsBoolean) return v is "t" or "true" ? "true" : "false";
        if (c.IsNumeric && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var dv) && !double.IsNaN(dv) && !double.IsInfinity(dv)) return v;
        if (c.IsJson)
        {
            try { using var _ = JsonDocument.Parse(v); return v; } catch { /* fall through */ }
        }
        return JsonSerializer.Serialize(v);
    }

    private static void WriteJson(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, bool lines)
    {
        var names = cols.Select(c => JsonSerializer.Serialize(c.Name)).ToArray();
        bool first = true;
        if (!lines) w.Write("[\n");
        foreach (var r in rows)
        {
            if (!lines && !first) w.Write(",\n");
            first = false;
            w.Write(lines ? "{" : "  {");
            for (int i = 0; i < cols.Count; i++)
            {
                if (i > 0) w.Write(", ");
                w.Write(names[i]);
                w.Write(": ");
                w.Write(JsonValue(cols[i], i < r.Length ? r[i] : null));
            }
            w.Write("}");
            if (lines) w.Write('\n');
        }
        if (!lines) w.Write(first ? "]" : "\n]");
    }

    public static string SqlLiteral(FormatColumn c, string? v)
    {
        if (v == null) return "NULL";
        if (c.IsBoolean) return v is "t" or "true" ? "true" : "false";
        if (c.IsNumeric && decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return v;
        return Ident.Literal(v);
    }

    private static void WriteInserts(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, string table)
    {
        var head = $"INSERT INTO {table} ({string.Join(", ", cols.Select(c => Ident.Quote(c.Name)))}) VALUES ";
        foreach (var r in rows)
        {
            w.Write(head);
            w.Write('(');
            for (int i = 0; i < cols.Count; i++)
            {
                if (i > 0) w.Write(", ");
                w.Write(SqlLiteral(cols[i], r[i]));
            }
            w.Write(");\n");
        }
    }

    private static void WriteMarkdown(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, string nullText)
    {
        static string Esc(string? s) => (s ?? "").Replace("|", "\\|").Replace("\r", "").Replace("\n", "<br>");
        w.Write("| " + string.Join(" | ", cols.Select(c => Esc(c.Name))) + " |\n");
        w.Write("|" + string.Join("|", cols.Select(c => c.IsNumeric ? "---:" : "---")) + "|\n");
        foreach (var r in rows) w.Write("| " + string.Join(" | ", r.Select(v => Esc(v ?? nullText))) + " |\n");
    }

    private static void WriteHtml(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows)
    {
        static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");
        w.Write("<table>\n<thead><tr>");
        foreach (var c in cols) w.Write($"<th>{E(c.Name)}</th>");
        w.Write("</tr></thead>\n<tbody>\n");
        foreach (var r in rows)
        {
            w.Write("<tr>");
            foreach (var v in r) w.Write(v == null ? "<td><i>NULL</i></td>" : $"<td>{E(v)}</td>");
            w.Write("</tr>\n");
        }
        w.Write("</tbody>\n</table>\n");
    }

    private static void WriteXml(TextWriter w, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, string rowName)
    {
        static string E(string? s) => System.Security.SecurityElement.Escape(s ?? "") ?? "";
        static string Tag(string n) { var t = new string(n.Select(ch => char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_').ToArray()); return t.Length == 0 || char.IsDigit(t[0]) ? "_" + t : t; }
        var tags = cols.Select(c => Tag(c.Name)).ToArray();
        w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<rows>\n");
        foreach (var r in rows)
        {
            w.Write($"  <{Tag(rowName)}>");
            for (int i = 0; i < cols.Count; i++)
                w.Write(r[i] == null ? $"<{tags[i]} null=\"true\"/>" : $"<{tags[i]}>{E(r[i])}</{tags[i]}>");
            w.Write($"</{Tag(rowName)}>\n");
        }
        w.Write("</rows>\n");
    }
}
