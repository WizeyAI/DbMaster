using System.IO.Compression;
using System.Text.Json;
using System.Xml;

namespace DbMaster.Core.Transfer;

public enum SourceFormat { Csv, Json, JsonLines, Xlsx }

/// <summary>A tabular source for import: column names plus a stream of string rows (null = SQL NULL).</summary>
public interface IRowSource : IDisposable
{
    IReadOnlyList<string> Columns { get; }
    IEnumerable<string?[]> Rows();
    /// <summary>Approximate progress 0..1 (by bytes where possible).</summary>
    double Progress { get; }
}

public sealed class CsvSource : IRowSource
{
    private readonly string _path;
    private readonly CsvOptions _o;
    private readonly FileStream _fs;
    private readonly CsvReader _reader;
    private readonly string[]? _first;
    public IReadOnlyList<string> Columns { get; }
    public bool EmptyIsNull { get; set; } = true;
    public string? NullText { get; set; }

    public CsvSource(string path, CsvOptions o)
    {
        _path = path;
        _o = o;
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        _reader = new CsvReader(new StreamReader(_fs, o.Encoding ?? CsvReader.DetectEncoding(path), true, 1 << 16), o);
        _first = _reader.Read();
        if (_first == null) Columns = Array.Empty<string>();
        else if (o.HasHeader) Columns = _first.Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"column{i + 1}" : h.Trim()).ToArray();
        else Columns = _first.Select((_, i) => $"column{i + 1}").ToArray();
    }

    public double Progress => _fs.Length == 0 ? 1 : (double)_fs.Position / _fs.Length;

    public IEnumerable<string?[]> Rows()
    {
        if (_first != null && !_o.HasHeader) yield return Normalize(_first);
        string[]? r;
        while ((r = _reader.Read()) != null) yield return Normalize(r);
    }

    private string?[] Normalize(string[] r)
    {
        var row = new string?[Columns.Count];
        for (int i = 0; i < row.Length && i < r.Length; i++)
        {
            var v = r[i];
            row[i] = (EmptyIsNull && v.Length == 0) || (NullText != null && v == NullText) ? null : v;
        }
        return row;
    }

    public void Dispose() => _reader.Dispose();
}

/// <summary>JSON array of objects, or JSON Lines. Columns are the union of keys in the first 1,000 objects.</summary>
public sealed class JsonSource : IRowSource
{
    private readonly string _path;
    private readonly bool _lines;
    private long _done, _total;
    public IReadOnlyList<string> Columns { get; }

    public JsonSource(string path, bool lines)
    {
        _path = path;
        _lines = lines;
        var keys = new List<string>();
        foreach (var obj in Objects().Take(1000))
            foreach (var p in obj.EnumerateObject())
                if (!keys.Contains(p.Name)) keys.Add(p.Name);
        Columns = keys;
    }

    public double Progress => _total == 0 ? 0 : (double)_done / _total;

    private IEnumerable<JsonElement> Objects()
    {
        if (_lines)
        {
            foreach (var line in File.ReadLines(_path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var doc = JsonDocument.Parse(line);
                yield return doc.RootElement.Clone();
            }
            yield break;
        }
        using var fs = File.OpenRead(_path);
        using var d = JsonDocument.Parse(fs);
        var root = d.RootElement;
        var arr = root.ValueKind == JsonValueKind.Array ? root : root.EnumerateObject().FirstOrDefault(p => p.Value.ValueKind == JsonValueKind.Array).Value;
        if (arr.ValueKind != JsonValueKind.Array) yield break;
        _total = arr.GetArrayLength();
        foreach (var e in arr.EnumerateArray()) if (e.ValueKind == JsonValueKind.Object) yield return e.Clone();
    }

    public IEnumerable<string?[]> Rows()
    {
        foreach (var obj in Objects())
        {
            _done++;
            var row = new string?[Columns.Count];
            for (int i = 0; i < Columns.Count; i++)
            {
                if (!obj.TryGetProperty(Columns[i], out var v)) continue;
                row[i] = v.ValueKind switch
                {
                    JsonValueKind.Null or JsonValueKind.Undefined => null,
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => v.GetRawText(),
                    _ => v.GetRawText(), // objects and arrays go in as JSON text
                };
            }
            yield return row;
        }
    }

    public void Dispose() { }
}

/// <summary>Minimal streaming .xlsx reader (shared strings, inline strings, numbers, booleans) for the first or a named sheet.</summary>
public sealed class XlsxSource : IRowSource
{
    private readonly string _path;
    private readonly string? _sheet;
    private readonly bool _header;
    private List<string> _shared = new();
    private string _sheetPath = "xl/worksheets/sheet1.xml";
    private double _progress;
    public IReadOnlyList<string> Columns { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> SheetNames { get; private set; } = Array.Empty<string>();

    public XlsxSource(string path, string? sheet = null, bool header = true)
    {
        _path = path;
        _sheet = sheet;
        _header = header;
        using var zip = ZipFile.OpenRead(path);
        LoadWorkbook(zip);
        var first = ReadRows(zip).FirstOrDefault();
        Columns = first == null ? Array.Empty<string>() :
            header ? first.Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"column{i + 1}" : h!.Trim()).ToList() : first.Select((_, i) => $"column{i + 1}").ToList();
    }

    public double Progress => _progress;

    private void LoadWorkbook(ZipArchive zip)
    {
        var ss = zip.GetEntry("xl/sharedStrings.xml");
        if (ss != null)
        {
            using var r = XmlReader.Create(ss.Open());
            var sb = new System.Text.StringBuilder();
            bool inSi = false;
            while (r.Read())
            {
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "si") { inSi = true; sb.Clear(); }
                else if (r.NodeType == XmlNodeType.Element && r.LocalName == "t" && inSi) sb.Append(r.ReadElementContentAsString());
                else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "si") { _shared.Add(sb.ToString()); inSi = false; }
            }
        }
        var names = new List<(string name, string rid)>();
        using (var r = XmlReader.Create(zip.GetEntry("xl/workbook.xml")!.Open()))
            while (r.Read())
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "sheet")
                    names.Add((r.GetAttribute("name") ?? "", r.GetAttribute("id", "http://schemas.openxmlformats.org/officeDocument/2006/relationships") ?? ""));
        SheetNames = names.Select(n => n.name).ToList();
        var target = _sheet == null ? names.FirstOrDefault() : names.FirstOrDefault(n => n.name == _sheet);
        var rels = zip.GetEntry("xl/_rels/workbook.xml.rels");
        if (rels != null && target.rid != "")
        {
            using var r = XmlReader.Create(rels.Open());
            while (r.Read())
                if (r.NodeType == XmlNodeType.Element && r.LocalName == "Relationship" && r.GetAttribute("Id") == target.rid)
                {
                    var t = r.GetAttribute("Target") ?? "";
                    _sheetPath = t.StartsWith('/') ? t.TrimStart('/') : "xl/" + t;
                }
        }
    }

    private static int ColIndex(string cellRef)
    {
        int n = 0;
        foreach (var ch in cellRef)
        {
            if (!char.IsLetter(ch)) break;
            n = n * 26 + (char.ToUpperInvariant(ch) - 'A' + 1);
        }
        return n - 1;
    }

    private IEnumerable<string?[]> ReadRows(ZipArchive zip)
    {
        var entry = zip.GetEntry(_sheetPath);
        if (entry == null) yield break;
        long total = Math.Max(1, entry.Length);
        using var s = entry.Open();
        using var counting = new CountingStream(s);
        using var r = XmlReader.Create(counting);
        List<string?>? row = null;
        string? type = null;
        int col = 0;
        while (r.Read())
        {
            if (r.NodeType == XmlNodeType.Element && r.LocalName == "row") row = new List<string?>();
            else if (r.NodeType == XmlNodeType.Element && r.LocalName == "c" && row != null)
            {
                type = r.GetAttribute("t");
                var reference = r.GetAttribute("r");
                col = reference != null ? ColIndex(reference) : row.Count;
                if (r.IsEmptyElement) continue;
            }
            else if (r.NodeType == XmlNodeType.Element && (r.LocalName == "v" || (r.LocalName == "t" && type == "inlineStr")) && row != null)
            {
                var text = r.ReadElementContentAsString();
                string? value = type switch
                {
                    "s" => int.TryParse(text, out var i) && i < _shared.Count ? _shared[i] : text,
                    "b" => text == "1" ? "true" : "false",
                    _ => text,
                };
                while (row.Count < col) row.Add(null);
                if (row.Count == col) row.Add(value); else row[col] = value;
            }
            else if (r.NodeType == XmlNodeType.EndElement && r.LocalName == "row" && row != null)
            {
                _progress = (double)counting.Position / total;
                yield return row.ToArray();
                row = null;
            }
        }
        _progress = 1;
    }

    public IEnumerable<string?[]> Rows()
    {
        using var zip = ZipFile.OpenRead(_path);
        bool first = true;
        foreach (var r in ReadRows(zip))
        {
            if (first && _header) { first = false; continue; }
            first = false;
            var row = new string?[Columns.Count];
            Array.Copy(r, row, Math.Min(r.Length, row.Length));
            if (row.All(v => v == null)) continue;
            yield return row;
        }
    }

    public void Dispose() { }

    private sealed class CountingStream(Stream inner) : Stream
    {
        public long Count;
        public override int Read(byte[] buffer, int offset, int count) { var n = inner.Read(buffer, offset, count); Count += n; return n; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => Count; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

public static class RowSourceFactory
{
    public static SourceFormat Guess(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".json" => SourceFormat.Json,
        ".jsonl" or ".ndjson" => SourceFormat.JsonLines,
        ".xlsx" => SourceFormat.Xlsx,
        _ => SourceFormat.Csv,
    };

    public static IRowSource Open(string path, SourceFormat format, CsvOptions? csv = null, bool emptyIsNull = true, string? nullText = null, string? sheet = null) => format switch
    {
        SourceFormat.Json => new JsonSource(path, false),
        SourceFormat.JsonLines => new JsonSource(path, true),
        SourceFormat.Xlsx => new XlsxSource(path, sheet, csv?.HasHeader ?? true),
        _ => new CsvSource(path, csv ?? new CsvOptions { Delimiter = CsvReader.DetectDelimiter(path) }) { EmptyIsNull = emptyIsNull, NullText = nullText },
    };
}
