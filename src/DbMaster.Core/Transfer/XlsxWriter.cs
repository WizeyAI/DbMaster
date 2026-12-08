using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace DbMaster.Core.Transfer;

/// <summary>
/// Streams a single-sheet .xlsx without any third-party dependency. Uses inline strings, so memory stays flat
/// regardless of row count. Numbers and booleans are written as typed cells; the header row is bold and frozen.
/// </summary>
public static class XlsxWriter
{
    public static long Write(string path, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, string sheetName = "Sheet1")
    {
        using var fs = File.Create(path);
        return Write(fs, cols, rows, sheetName);
    }

    public static long Write(Stream output, IReadOnlyList<FormatColumn> cols, IEnumerable<string?[]> rows, string sheetName = "Sheet1")
    {
        long count = 0;
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        void Entry(string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Fastest);
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(content);
        }
        Entry("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
        Entry("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
        Entry("xl/_rels/workbook.xml.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>""");
        var safeName = SecurityElement.Escape(new string(sheetName.Where(ch => !"[]:*?/\\".Contains(ch)).Take(31).ToArray()));
        if (string.IsNullOrEmpty(safeName)) safeName = "Sheet1";
        Entry("xl/workbook.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="{safeName}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
        Entry("xl/styles.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="2"><xf fontId="0"/><xf fontId="1" applyFont="1"/></cellXfs></styleSheet>""");

        var sheet = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest);
        using (var w = new StreamWriter(sheet.Open(), new UTF8Encoding(false)))
        {
            w.Write("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><sheetData>""");
            w.Write("<row r=\"1\">");
            for (int c = 0; c < cols.Count; c++) w.Write($"<c r=\"{Ref(c, 1)}\" t=\"inlineStr\" s=\"1\"><is><t>{Esc(cols[c].Name)}</t></is></c>");
            w.Write("</row>");
            int r = 1;
            foreach (var row in rows)
            {
                r++;
                count++;
                w.Write($"<row r=\"{r}\">");
                for (int c = 0; c < cols.Count; c++)
                {
                    var v = c < row.Length ? row[c] : null;
                    if (v == null) continue;
                    var col = cols[c];
                    if (col.IsNumeric && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsNaN(d) && !double.IsInfinity(d))
                        w.Write($"<c r=\"{Ref(c, r)}\"><v>{v}</v></c>");
                    else if (col.IsBoolean)
                        w.Write($"<c r=\"{Ref(c, r)}\" t=\"b\"><v>{(v is "t" or "true" ? 1 : 0)}</v></c>");
                    else
                        w.Write($"<c r=\"{Ref(c, r)}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">{Esc(v.Length > 32767 ? v[..32767] : v)}</t></is></c>");
                }
                w.Write("</row>");
            }
            w.Write("</sheetData></worksheet>");
        }
        return count;
    }

    private static string Esc(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            if (ch < 0x20 && ch != '\t' && ch != '\n' && ch != '\r') continue; // invalid in XML
            sb.Append(ch switch { '<' => "&lt;", '>' => "&gt;", '&' => "&amp;", '"' => "&quot;", _ => ch.ToString() });
        }
        return sb.ToString();
    }

    public static string ColumnName(int index)
    {
        var s = "";
        index++;
        while (index > 0) { int m = (index - 1) % 26; s = (char)('A' + m) + s; index = (index - 1) / 26; }
        return s;
    }

    private static string Ref(int col, int row) => ColumnName(col) + row.ToString(CultureInfo.InvariantCulture);
}
