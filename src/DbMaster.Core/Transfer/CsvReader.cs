using System.Text;

namespace DbMaster.Core.Transfer;

public sealed class CsvOptions
{
    public char Delimiter { get; set; } = ',';
    public char Quote { get; set; } = '"';
    public bool HasHeader { get; set; } = true;
    public int SkipLines { get; set; }
    public Encoding? Encoding { get; set; }
}

/// <summary>Streaming RFC 4180 reader: quoted fields, embedded delimiters and newlines, doubled quotes, any line ending.</summary>
public sealed class CsvReader : IDisposable
{
    private readonly TextReader _r;
    private readonly CsvOptions _o;
    private readonly StringBuilder _field = new();
    public long LineNumber { get; private set; }

    public CsvReader(TextReader reader, CsvOptions options)
    {
        _r = reader;
        _o = options;
        for (int i = 0; i < options.SkipLines; i++) { _r.ReadLine(); LineNumber++; }
    }

    public static CsvReader Open(string path, CsvOptions o)
    {
        var enc = o.Encoding ?? DetectEncoding(path);
        return new CsvReader(new StreamReader(path, enc, detectEncodingFromByteOrderMarks: true, bufferSize: 1 << 16), o);
    }

    /// <summary>UTF-8 unless the file has a BOM or contains bytes that are not valid UTF-8 (then Windows-1252/Latin-1).</summary>
    public static Encoding DetectEncoding(string path)
    {
        var buf = new byte[Math.Min(1 << 16, new FileInfo(path).Length)];
        using (var fs = File.OpenRead(path)) fs.ReadExactly(buf, 0, buf.Length);
        if (buf.Length >= 2 && ((buf[0] == 0xFF && buf[1] == 0xFE) || (buf[0] == 0xFE && buf[1] == 0xFF))) return Encoding.Unicode;
        try { new UTF8Encoding(false, true).GetString(buf, 0, TrimPartialUtf8(buf)); return new UTF8Encoding(false); }
        catch (DecoderFallbackException) { return Encoding.Latin1; }
    }

    private static int TrimPartialUtf8(byte[] b)
    {
        int n = b.Length;
        for (int i = 1; i <= 3 && i <= n; i++)
        {
            var c = b[n - i];
            if ((c & 0xC0) == 0x80) continue;
            if ((c & 0x80) == 0) return n;
            int len = (c & 0xE0) == 0xC0 ? 2 : (c & 0xF0) == 0xE0 ? 3 : 4;
            return i < len ? n - i : n;
        }
        return n;
    }

    /// <summary>Guesses the delimiter from the first lines: the candidate with the most consistent non-zero count wins.</summary>
    public static char DetectDelimiter(string path, Encoding? enc = null)
    {
        var lines = File.ReadLines(path, enc ?? DetectEncoding(path)).Take(20).Where(l => l.Length > 0).ToList();
        if (lines.Count == 0) return ',';
        char best = ',';
        double bestScore = -1;
        foreach (var d in new[] { ',', ';', '\t', '|' })
        {
            var counts = lines.Select(l => CountOutsideQuotes(l, d)).ToList();
            if (counts[0] == 0) continue;
            double consistency = counts.Count(c => c == counts[0]) / (double)counts.Count;
            double score = consistency * 100 + counts[0];
            if (score > bestScore) { bestScore = score; best = d; }
        }
        return best;
    }

    private static int CountOutsideQuotes(string line, char d)
    {
        int n = 0;
        bool q = false;
        foreach (var ch in line)
        {
            if (ch == '"') q = !q;
            else if (ch == d && !q) n++;
        }
        return n;
    }

    /// <summary>Returns the next record, or null at end of file. Empty lines are skipped.</summary>
    public string[]? Read()
    {
        var fields = new List<string>();
        _field.Clear();
        bool inQuotes = false, any = false, wasQuoted = false;
        while (true)
        {
            int c = _r.Read();
            if (c < 0)
            {
                if (!any && _field.Length == 0 && fields.Count == 0) return null;
                fields.Add(_field.ToString());
                LineNumber++;
                return fields.ToArray();
            }
            any = true;
            char ch = (char)c;
            if (inQuotes)
            {
                if (ch == _o.Quote)
                {
                    if (_r.Peek() == _o.Quote) { _r.Read(); _field.Append(ch); }
                    else inQuotes = false;
                }
                else _field.Append(ch);
                continue;
            }
            if (ch == _o.Quote && _field.Length == 0 && !wasQuoted) { inQuotes = true; wasQuoted = true; continue; }
            if (ch == _o.Delimiter) { fields.Add(_field.ToString()); _field.Clear(); wasQuoted = false; continue; }
            if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && _r.Peek() == '\n') _r.Read();
                LineNumber++;
                if (fields.Count == 0 && _field.Length == 0 && !wasQuoted) { any = false; continue; } // blank line
                fields.Add(_field.ToString());
                return fields.ToArray();
            }
            _field.Append(ch);
        }
    }

    public void Dispose() => _r.Dispose();
}
