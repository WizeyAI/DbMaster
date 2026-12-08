using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DbMaster.Core.Transfer;

/// <summary>Suggests a PostgreSQL type for each column from sample values (most specific type that fits every non-null value).</summary>
public static partial class TypeInference
{
    [GeneratedRegex(@"^-?\d+$")] private static partial Regex IntRx();
    [GeneratedRegex(@"^-?(\d+\.?\d*|\.\d+)([eE][-+]?\d+)?$")] private static partial Regex NumRx();
    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")] private static partial Regex UuidRx();
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")] private static partial Regex DateRx();
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}(:\d{2}(\.\d+)?)?$")] private static partial Regex TsRx();
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}[ T]\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}(:?\d{2})?)$")] private static partial Regex TsTzRx();

    private static readonly string[] Order = { "boolean", "integer", "bigint", "numeric", "date", "timestamp", "timestamptz", "uuid", "jsonb", "text" };

    public static string Infer(IEnumerable<string?> values)
    {
        var candidates = new HashSet<string>(Order);
        int seen = 0, maxLen = 0;
        foreach (var raw in values)
        {
            if (raw == null) continue;
            var v = raw.Trim();
            if (v.Length == 0) continue;
            seen++;
            maxLen = Math.Max(maxLen, v.Length);
            if (!(v.ToLowerInvariant() is "true" or "false" or "t" or "f" or "yes" or "no")) candidates.Remove("boolean");
            if (v.Length > 1 && (v[0] == '0' || v.StartsWith("-0")) && v.TrimStart('-')[0] == '0' && v.TrimStart('-').Length > 1 && char.IsDigit(v.TrimStart('-')[1]))
            {
                // leading zeros (zip codes, phone numbers, account numbers) must stay text
                candidates.Remove("integer"); candidates.Remove("bigint"); candidates.Remove("numeric");
            }
            if (!IntRx().IsMatch(v) || !int.TryParse(v, out _)) candidates.Remove("integer");
            if (!IntRx().IsMatch(v) || !long.TryParse(v, out _)) candidates.Remove("bigint");
            if (!NumRx().IsMatch(v)) candidates.Remove("numeric");
            if (!DateRx().IsMatch(v) || !DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) candidates.Remove("date");
            if (!TsRx().IsMatch(v)) candidates.Remove("timestamp");
            if (!TsTzRx().IsMatch(v)) candidates.Remove("timestamptz");
            if (!UuidRx().IsMatch(v)) candidates.Remove("uuid");
            if (!(v.StartsWith('{') || v.StartsWith('[')) || !IsJson(v)) candidates.Remove("jsonb");
            if (candidates.Count == 1) break;
        }
        if (seen == 0) return "text";
        return Order.First(candidates.Contains);
    }

    private static bool IsJson(string s)
    {
        try { using var _ = JsonDocument.Parse(s); return true; } catch { return false; }
    }

    public static List<string> InferAll(IReadOnlyList<string> columns, IReadOnlyList<string?[]> sample) =>
        columns.Select((_, i) => Infer(sample.Select(r => i < r.Length ? r[i] : null))).ToList();

    /// <summary>Lower-case, underscore column names that do not need quoting.</summary>
    public static string SafeName(string header)
    {
        var s = Regex.Replace(header.Trim().ToLowerInvariant(), @"[^a-z0-9_]+", "_").Trim('_');
        if (s.Length == 0) s = "column";
        if (char.IsDigit(s[0])) s = "c_" + s;
        return s.Length > 63 ? s[..63] : s;
    }
}
