using System.Globalization;
using System.Text.RegularExpressions;

namespace DbMaster.Core.Editing;

public enum TemporalKind { None, Date, Time, Timestamp, TimestampTz }

/// <summary>
/// Parsing and formatting of PostgreSQL date/time text, and Unix time conversion. Used by the value helpers in the
/// grid and by date suggestions in the SQL editor.
/// </summary>
public static partial class Temporal
{
    public static TemporalKind KindOf(string typeName, uint typeOid = 0) => typeName.EndsWith("[]", StringComparison.Ordinal) ? TemporalKind.None : typeOid switch
    {
        1082 => TemporalKind.Date,
        1083 or 1266 => TemporalKind.Time,
        1114 => TemporalKind.Timestamp,
        1184 => TemporalKind.TimestampTz,
        _ => typeName.ToLowerInvariant() switch
        {
            "date" => TemporalKind.Date,
            var t when t.StartsWith("timestamp") && (t.Contains("with time zone") && !t.Contains("without")) => TemporalKind.TimestampTz,
            "timestamptz" => TemporalKind.TimestampTz,
            var t when t.StartsWith("timestamp") => TemporalKind.Timestamp,
            var t when t.StartsWith("time") || t == "timetz" => TemporalKind.Time,
            _ => TemporalKind.None,
        },
    };

    public static bool IsInteger(string typeName, uint typeOid = 0) =>
        typeOid is 20 or 21 or 23 || typeName is "bigint" or "integer" or "smallint" or "int8" or "int4" or "int2";

    [GeneratedRegex(@"^\s*(?:(?<y>[0-9]{4})-(?<mo>[0-9]{1,2})-(?<d>[0-9]{1,2}))?(?:[ T]?(?<h>[0-9]{1,2}):(?<mi>[0-9]{2})(?::(?<s>[0-9]{2})(?<f>\.[0-9]+)?)?)?\s*(?<tz>Z|[+-][0-9]{2}(?::?[0-9]{2})?)?\s*$")]
    private static partial Regex Pattern();

    /// <summary>Parses "2026-10-11", "2026-10-11 00:09:18.5225+03", "00:09:18", ISO "T" forms. Offset is null when absent.</summary>
    public static bool TryParse(string? text, out DateTime value, out TimeSpan? offset)
    {
        value = default;
        offset = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var m = Pattern().Match(text);
        if (!m.Success || (!m.Groups["y"].Success && !m.Groups["h"].Success)) return false;
        try
        {
            int y = m.Groups["y"].Success ? int.Parse(m.Groups["y"].Value) : 1, mo = m.Groups["mo"].Success ? int.Parse(m.Groups["mo"].Value) : 1, d = m.Groups["d"].Success ? int.Parse(m.Groups["d"].Value) : 1;
            int h = m.Groups["h"].Success ? int.Parse(m.Groups["h"].Value) : 0, mi = m.Groups["mi"].Success ? int.Parse(m.Groups["mi"].Value) : 0, s = m.Groups["s"].Success ? int.Parse(m.Groups["s"].Value) : 0;
            value = new DateTime(y, mo, d, h, mi, s, DateTimeKind.Unspecified);
            if (m.Groups["f"].Success)
                value = value.AddTicks((long)Math.Round(double.Parse("0" + m.Groups["f"].Value, CultureInfo.InvariantCulture) * TimeSpan.TicksPerSecond));
            if (m.Groups["tz"].Success) offset = ParseOffset(m.Groups["tz"].Value);
            return true;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or FormatException or OverflowException) { return false; }
    }

    public static TimeSpan? ParseOffset(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        text = text.Trim();
        if (text is "Z" or "z") return TimeSpan.Zero;
        var m = Regex.Match(text, @"^([+-])([0-9]{1,2})(?::?([0-9]{2}))?$");
        if (!m.Success) return null;
        var ts = new TimeSpan(int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0, 0);
        return m.Groups[1].Value == "-" ? -ts : ts;
    }

    public static string FormatOffset(TimeSpan offset) =>
        (offset < TimeSpan.Zero ? "-" : "+") + offset.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>Text PostgreSQL accepts for the kind; fractional seconds only when present.</summary>
    public static string Format(TemporalKind kind, DateTime value, TimeSpan? offset = null)
    {
        var time = value.ToString(value.Ticks % TimeSpan.TicksPerSecond == 0 ? "HH:mm:ss" : "HH:mm:ss.FFFFFF", CultureInfo.InvariantCulture);
        return kind switch
        {
            TemporalKind.Date => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TemporalKind.Time => time + (offset is { } o ? FormatOffset(o) : ""), // offset only for time with time zone values
            TemporalKind.TimestampTz => value.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture) + time + FormatOffset(offset ?? TimeZoneInfo.Local.GetUtcOffset(value)),
            _ => value.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture) + time,
        };
    }

    /// <summary>Values of 10^11 and above are taken as milliseconds (seconds that large are past year 5000).</summary>
    public static bool LooksLikeMilliseconds(long unix) => Math.Abs(unix) >= 100_000_000_000L;

    public static DateTimeOffset FromUnix(long unix, bool? milliseconds = null) =>
        (milliseconds ?? LooksLikeMilliseconds(unix)) ? DateTimeOffset.FromUnixTimeMilliseconds(unix) : DateTimeOffset.FromUnixTimeSeconds(unix);

    /// <summary>Like <see cref="FromUnix"/>, false for values outside the supported date range (years 1 to 9999).</summary>
    public static bool TryFromUnix(long unix, out DateTimeOffset value, bool? milliseconds = null)
    {
        try { value = FromUnix(unix, milliseconds); return true; }
        catch (ArgumentOutOfRangeException) { value = default; return false; }
    }

    public static long ToUnix(DateTimeOffset value, bool milliseconds) => milliseconds ? value.ToUnixTimeMilliseconds() : value.ToUnixTimeSeconds();

    /// <summary>A date/time from a value as stored (text) in a column of the given kind, as an absolute instant.</summary>
    public static DateTimeOffset? ToInstant(TemporalKind kind, string? text)
    {
        if (!TryParse(text, out var v, out var off)) return null;
        var offset = off ?? (kind == TemporalKind.TimestampTz ? TimeSpan.Zero : TimeZoneInfo.Local.GetUtcOffset(v));
        return new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Unspecified), offset);
    }
}
