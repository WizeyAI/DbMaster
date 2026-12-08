using System.Globalization;
using System.Text.RegularExpressions;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Sql;
using DbMaster.Core.Transfer;

namespace DbMaster.Core.Analysis;

public enum MockKind
{
    Default, Null, Integer, Decimal, Boolean, Date, Timestamp, Time, Uuid, Text, FirstName, LastName, FullName, Email, Phone,
    City, Country, Address, Company, Url, Word, Sentence, Paragraph, Json, Ip, Values, ForeignKey, Constant, RowNumber,
}

public sealed class MockColumn
{
    public string Name { get; init; } = "";
    public string DataType { get; init; } = "";
    public bool NotNull { get; init; }
    public bool HasDefault { get; init; }
    public bool Unique { get; set; }
    public MockKind Kind { get; set; }
    public int NullPercent { get; set; }
    public double Min { get; set; } = 1;
    public double Max { get; set; } = 1000;
    public int Scale { get; set; }
    public int? MaxLength { get; set; }
    /// <summary>Candidate values for Values / ForeignKey kinds (enum labels, referenced keys).</summary>
    public List<string> Values { get; set; } = new();
    /// <summary>Columns of one multi-column foreign key share a group so they get values from the same referenced row.</summary>
    public int FkGroup { get; set; } = -1;
    public int FkIndex { get; set; }
    public string? Constant { get; set; }
    public string? Note { get; set; }

    public static IReadOnlyList<MockKind> AllKinds { get; } = Enum.GetValues<MockKind>();
}

/// <summary>Generates realistic-looking test rows for a table and loads them with COPY.</summary>
public static class MockData
{
    private static readonly string[] First = { "Olivia", "Liam", "Emma", "Noah", "Ava", "Elijah", "Sofia", "Lucas", "Mia", "Omar", "Layla", "Yusuf", "Hana", "Kenji", "Aisha", "Mateo", "Zara", "Ivan", "Chloe", "Arjun", "Nora", "Felix", "Leila", "Diego", "Ines", "Samir", "Maya", "Jonas", "Amira", "Theo" };
    private static readonly string[] Last = { "Smith", "Garcia", "Kim", "Nguyen", "Müller", "Rossi", "Haddad", "Khan", "Silva", "Novak", "Tanaka", "Okafor", "Johansson", "Dubois", "Cohen", "Patel", "Hughes", "Moreau", "Kowalski", "Santos", "Ali", "Berg", "Costa", "Fischer", "Lopez" };
    private static readonly string[] Cities = { "Lisbon", "Toronto", "Osaka", "Nairobi", "Berlin", "Austin", "Dubai", "Melbourne", "Bogotá", "Oslo", "Seoul", "Cairo", "Dublin", "Lyon", "Pune", "Riyadh", "Prague", "Denver" };
    private static readonly string[] Countries = { "Portugal", "Canada", "Japan", "Kenya", "Germany", "United States", "United Arab Emirates", "Australia", "Colombia", "Norway", "South Korea", "Egypt", "Ireland", "France", "India", "Saudi Arabia", "Czechia" };
    private static readonly string[] Streets = { "Main St", "Oak Avenue", "Harbor Road", "King Street", "Maple Drive", "Station Road", "Park Lane", "River Way", "Hill Crescent" };
    private static readonly string[] CompanyA = { "Blue", "North", "Bright", "Iron", "Silver", "Rapid", "Green", "Quantum", "Summit", "Atlas" };
    private static readonly string[] CompanyB = { "Systems", "Labs", "Logistics", "Foods", "Analytics", "Works", "Partners", "Retail", "Energy", "Media" };
    private static readonly string[] Words = "lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor incididunt ut labore et dolore magna aliqua enim minim veniam quis nostrud exercitation ullamco laboris nisi aliquip commodo consequat".Split(' ');
    private static readonly string[] Domains = { "example.com", "example.org", "mail.test", "corp.example" };

    /// <summary>Inspects a table and proposes a generator for each column.</summary>
    public static async Task<List<MockColumn>> PlanAsync(ServerSession server, string database, string schema, string table, CancellationToken ct = default)
    {
        var cat = new CatalogService(server, database);
        var rel = await cat.ResolveRelationAsync(schema, table, ct) ?? throw new InvalidOperationException($"Table {schema}.{table} not found.");
        var cols = await cat.ListColumnsAsync(rel.Oid, ct);
        var plan = new List<MockColumn>();
        await cat.WithConnAsync(async c =>
        {
            var unique = (await Db.QueryAsync(c, @"
select a.attname from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = i.indkey[0]
where i.indrelid = $1 and i.indisunique and i.indnkeyatts = 1", r => r.S(0), ct, rel.Oid)).ToHashSet();
            var fks = await Db.QueryAsync(c, @"
select k.conname, k.confrelid::regclass::text,
       array(select a.attname::text from unnest(k.conkey) with ordinality u(n, o) join pg_attribute a on a.attrelid = k.conrelid and a.attnum = u.n order by u.o),
       array(select a.attname::text from unnest(k.confkey) with ordinality u(n, o) join pg_attribute a on a.attrelid = k.confrelid and a.attnum = u.n order by u.o)
from pg_constraint k where k.conrelid = $1 and k.contype = 'f'", r => (Name: r.S(0), Ref: r.S(1), Cols: r.Arr(2), RefCols: r.Arr(3)), ct, rel.Oid);

            foreach (var col in cols)
            {
                if (col.Generated != "") continue;
                var m = new MockColumn
                {
                    Name = col.Name, DataType = col.DataType, NotNull = col.NotNull, HasDefault = col.Default != null || col.Identity != "",
                    Unique = unique.Contains(col.Name),
                };
                Guess(m, col.EnumValues);
                if (col.Identity != "" || (col.Default?.StartsWith("nextval(", StringComparison.Ordinal) ?? false))
                {
                    m.Kind = MockKind.Default;
                    m.Note = "Uses its sequence";
                }
                else if (col.Default != null && !m.Unique && m.Kind is MockKind.Timestamp or MockKind.Date or MockKind.Uuid)
                {
                    m.Kind = MockKind.Default;
                    m.Note = "Uses its default";
                }
                if (!m.NotNull && m.Kind != MockKind.Default) m.NullPercent = 5;
                plan.Add(m);
            }

            var group = 0;
            foreach (var fk in fks)
            {
                var refSql = $"select {string.Join(", ", fk.RefCols.Select(x => Ident.Quote(x) + "::text"))} from {fk.Ref} limit 5000";
                var tuples = await Db.QueryAsync(c, refSql, r => Enumerable.Range(0, fk.RefCols.Length).Select(i => r.Str(i) ?? "").ToArray(), ct);
                for (int i = 0; i < fk.Cols.Length; i++)
                {
                    var m = plan.FirstOrDefault(p => p.Name == fk.Cols[i]);
                    if (m == null) continue;
                    m.Kind = MockKind.ForeignKey;
                    m.FkGroup = group;
                    m.FkIndex = i;
                    var idx = i;
                    m.Values = tuples.Select(t => fk.Cols.Length == 1 ? t[0] : string.Join("\u0001", t)).ToList();
                    m.Note = tuples.Count == 0 ? $"{fk.Ref} is empty" : $"From {fk.Ref} ({tuples.Count:N0} keys)";
                    if (tuples.Count == 0 && !m.NotNull) m.Kind = MockKind.Null;
                }
                group++;
            }
            if (unique.Count > 0)
                foreach (var m in plan.Where(p => p.Unique && p.Kind is MockKind.Integer or MockKind.Decimal))
                {
                    var max = await Db.ScalarAsync<string>(c, $"select max({Ident.Quote(m.Name)})::text from {rel.QualifiedName}", ct);
                    m.Min = (double.TryParse(max, NumberStyles.Float, CultureInfo.InvariantCulture, out var mx) ? Math.Floor(mx) : 0) + 1;
                    m.Kind = MockKind.RowNumber;
                }
            return true;
        }, ct);
        return plan;
    }

    private static void Guess(MockColumn m, string? enumValues)
    {
        var t = m.DataType.ToLowerInvariant();
        var n = m.Name.ToLowerInvariant();
        var len = Regex.Match(t, @"^(?:character varying|varchar|character|char)\((\d+)\)");
        if (len.Success) m.MaxLength = int.Parse(len.Groups[1].Value);
        if (enumValues != null)
        {
            m.Kind = MockKind.Values;
            m.Values = enumValues.Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
            return;
        }
        if (t.EndsWith("[]")) { m.Kind = m.NotNull ? MockKind.Constant : MockKind.Null; m.Constant = "{}"; return; }
        switch (t)
        {
            case "smallint": m.Kind = MockKind.Integer; m.Max = 100; return;
            case "integer" or "bigint" or "oid":
                m.Kind = MockKind.Integer;
                if (n.Contains("age")) { m.Min = 18; m.Max = 90; }
                else if (n.Contains("year")) { m.Min = 1990; m.Max = 2030; }
                else if (n.Contains("qty") || n.Contains("quantity") || n.Contains("count")) { m.Min = 1; m.Max = 20; }
                return;
            case "real" or "double precision": m.Kind = MockKind.Decimal; m.Scale = 3; return;
            case "boolean": m.Kind = MockKind.Boolean; return;
            case "date": m.Kind = MockKind.Date; return;
            case "uuid": m.Kind = MockKind.Uuid; return;
            case "json" or "jsonb": m.Kind = MockKind.Json; return;
            case "inet" or "cidr": m.Kind = MockKind.Ip; return;
            case "bytea": m.Kind = m.NotNull ? MockKind.Constant : MockKind.Null; m.Constant = "\\x00"; return;
            case "interval": m.Kind = MockKind.Constant; m.Constant = "1 day"; return;
        }
        if (t.StartsWith("numeric") || t.StartsWith("decimal") || t == "money")
        {
            m.Kind = MockKind.Decimal;
            var ps = Regex.Match(t, @"\((\d+),(\d+)\)");
            m.Scale = ps.Success ? int.Parse(ps.Groups[2].Value) : 2;
            if (ps.Success)
            {
                var digits = int.Parse(ps.Groups[1].Value) - m.Scale;
                m.Max = Math.Min(m.Max, Math.Pow(10, Math.Max(0, digits)) - 1);
            }
            if (n.Contains("price") || n.Contains("amount") || n.Contains("total") || n.Contains("cost")) { m.Min = 1; m.Max = Math.Min(m.Max, 500); }
            return;
        }
        if (t.StartsWith("timestamp")) { m.Kind = MockKind.Timestamp; return; }
        if (t.StartsWith("time")) { m.Kind = MockKind.Time; return; }
        if (t.StartsWith("text") || t.StartsWith("character") || t.StartsWith("varchar") || t == "citext" || t == "name")
        {
            m.Kind = n switch
            {
                _ when n.Contains("email") => MockKind.Email,
                _ when n is "first_name" or "firstname" or "given_name" => MockKind.FirstName,
                _ when n is "last_name" or "lastname" or "surname" or "family_name" => MockKind.LastName,
                _ when n is "name" or "full_name" or "fullname" or "customer_name" or "username" or "user_name" or "author" => MockKind.FullName,
                _ when n.Contains("phone") || n.Contains("mobile") => MockKind.Phone,
                _ when n.Contains("city") => MockKind.City,
                _ when n.Contains("country") => MockKind.Country,
                _ when n.Contains("address") || n.Contains("street") => MockKind.Address,
                _ when n.Contains("company") || n.Contains("organization") || n.Contains("vendor") => MockKind.Company,
                _ when n.Contains("url") || n.Contains("website") || n.Contains("link") => MockKind.Url,
                _ when n.Contains("description") || n.Contains("comment") || n.Contains("notes") || n.Contains("body") => MockKind.Paragraph,
                _ when n.Contains("title") || n.Contains("subject") || n.Contains("summary") => MockKind.Sentence,
                _ when n.Contains("status") || n.Contains("type") || n.Contains("code") || n.Contains("sku") || n.Contains("tag") => MockKind.Word,
                _ => MockKind.Text,
            };
            return;
        }
        m.Kind = m.NotNull ? MockKind.Text : MockKind.Null;
        m.Note = "Unknown type; review";
    }

    /// <summary>Lazily generates rows. Deterministic for a given seed.</summary>
    public static IEnumerable<string?[]> Generate(IReadOnlyList<MockColumn> cols, long count, int seed = 42)
    {
        var rnd = new Random(seed);
        var active = cols.Where(c => c.Kind != MockKind.Default).ToList();
        var groupPick = new Dictionary<int, string[]>();
        var baseDate = new DateTime(2024, 1, 1);
        for (long i = 0; i < count; i++)
        {
            groupPick.Clear();
            var first = Pick(rnd, First);
            var last = Pick(rnd, Last);
            var row = new string?[active.Count];
            for (int k = 0; k < active.Count; k++)
            {
                var c = active[k];
                if (c.NullPercent > 0 && rnd.Next(100) < c.NullPercent) { row[k] = null; continue; }
                string? v = c.Kind switch
                {
                    MockKind.Null => null,
                    MockKind.Integer => ((long)Math.Round(c.Min + rnd.NextDouble() * (c.Max - c.Min))).ToString(CultureInfo.InvariantCulture),
                    MockKind.Decimal => Math.Round(c.Min + rnd.NextDouble() * (c.Max - c.Min), Math.Clamp(c.Scale, 0, 15)).ToString("F" + Math.Clamp(c.Scale, 0, 15), CultureInfo.InvariantCulture),
                    MockKind.RowNumber => ((long)c.Min + i).ToString(CultureInfo.InvariantCulture),
                    MockKind.Boolean => rnd.Next(2) == 0 ? "true" : "false",
                    MockKind.Date => baseDate.AddDays(rnd.Next(-700, 700)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    MockKind.Timestamp => baseDate.AddSeconds(rnd.NextInt64(-60L * 86400 * 365, 60L * 86400 * 365)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    MockKind.Time => TimeSpan.FromSeconds(rnd.Next(86400)).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
                    MockKind.Uuid => NewGuid(rnd).ToString(),
                    MockKind.FirstName => first,
                    MockKind.LastName => last,
                    MockKind.FullName => $"{first} {last}",
                    MockKind.Email => $"{first.ToLowerInvariant()}.{last.ToLowerInvariant().Replace("ü", "u")}{(c.Unique ? i.ToString(CultureInfo.InvariantCulture) : rnd.Next(1000).ToString(CultureInfo.InvariantCulture))}@{Pick(rnd, Domains)}",
                    MockKind.Phone => $"+1-{rnd.Next(200, 999)}-{rnd.Next(200, 999)}-{rnd.Next(1000, 9999)}",
                    MockKind.City => Pick(rnd, Cities),
                    MockKind.Country => Pick(rnd, Countries),
                    MockKind.Address => $"{rnd.Next(1, 999)} {Pick(rnd, Streets)}",
                    MockKind.Company => $"{Pick(rnd, CompanyA)} {Pick(rnd, CompanyB)}",
                    MockKind.Url => $"https://{Pick(rnd, CompanyA).ToLowerInvariant()}{rnd.Next(100)}.{Pick(rnd, Domains)}/",
                    MockKind.Word => Pick(rnd, Words),
                    MockKind.Sentence => Sentence(rnd, 3, 8),
                    MockKind.Paragraph => string.Join(" ", Enumerable.Range(0, rnd.Next(2, 4)).Select(_ => Sentence(rnd, 6, 14))),
                    MockKind.Text => Sentence(rnd, 1, 3).TrimEnd('.'),
                    MockKind.Json => $"{{\"id\": {rnd.Next(1, 10000)}, \"tag\": \"{Pick(rnd, Words)}\", \"active\": {(rnd.Next(2) == 0 ? "true" : "false")}}}",
                    MockKind.Ip => $"10.{rnd.Next(256)}.{rnd.Next(256)}.{rnd.Next(1, 255)}",
                    MockKind.Values => c.Values.Count > 0 ? c.Values[rnd.Next(c.Values.Count)] : null,
                    MockKind.ForeignKey => PickFk(rnd, c, groupPick),
                    MockKind.Constant => c.Constant,
                    _ => null,
                };
                if (v != null && c.Unique && c.Kind is MockKind.Text or MockKind.Word or MockKind.FullName or MockKind.Company or MockKind.Sentence or MockKind.Url)
                    v += "-" + i.ToString(CultureInfo.InvariantCulture);
                if (v != null && c.MaxLength is int max && v.Length > max)
                    v = c.Unique ? v[^max..] : v[..max];
                row[k] = v;
            }
            yield return row;
        }
    }

    private static string? PickFk(Random rnd, MockColumn c, Dictionary<int, string[]> picks)
    {
        if (c.Values.Count == 0) return null;
        if (!picks.TryGetValue(c.FkGroup, out var tuple))
        {
            tuple = c.Values[rnd.Next(c.Values.Count)].Split('\u0001');
            picks[c.FkGroup] = tuple;
        }
        return c.FkIndex < tuple.Length ? tuple[c.FkIndex] : tuple[0];
    }

    private static string Pick(Random r, string[] a) => a[r.Next(a.Length)];

    private static string Sentence(Random r, int min, int max)
    {
        var w = Enumerable.Range(0, r.Next(min, max + 1)).Select(_ => Words[r.Next(Words.Length)]).ToList();
        w[0] = char.ToUpperInvariant(w[0][0]) + w[0][1..];
        return string.Join(" ", w) + ".";
    }

    private static Guid NewGuid(Random r)
    {
        Span<byte> b = stackalloc byte[16];
        r.NextBytes(b);
        b[7] = (byte)((b[7] & 0x0F) | 0x40);
        b[8] = (byte)((b[8] & 0x3F) | 0x80);
        return new Guid(b);
    }

    private sealed class MockSource(IReadOnlyList<MockColumn> cols, long count, int seed) : IRowSource
    {
        private long _n;
        public IReadOnlyList<string> Columns { get; } = cols.Where(c => c.Kind != MockKind.Default).Select(c => c.Name).ToList();
        public double Progress => count == 0 ? 1 : (double)_n / count;
        public IEnumerable<string?[]> Rows()
        {
            foreach (var r in Generate(cols, count, seed)) { _n++; yield return r; }
        }
        public void Dispose() { }
    }

    /// <summary>Generates and loads <paramref name="count"/> rows with COPY in one transaction.</summary>
    public static Task<ImportResult> InsertAsync(ServerSession server, string database, string schema, string table, IReadOnlyList<MockColumn> cols, long count,
        int seed = 42, IProgress<TransferProgress>? progress = null, CancellationToken ct = default)
    {
        var src = new MockSource(cols, count, seed);
        var opt = new ImportOptions
        {
            Schema = schema, Table = table, SingleTransaction = true,
            Mapping = src.Columns.Select(c => new ColumnMapping(c, c)).ToList(),
        };
        return Importer.ImportAsync(server, database, src, opt, progress, ct);
    }
}
