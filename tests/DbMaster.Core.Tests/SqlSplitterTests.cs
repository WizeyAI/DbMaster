using DbMaster.Core.Sql;

namespace DbMaster.Core.Tests;

public class SqlSplitterTests
{
    [Fact]
    public void Splits_Simple()
    {
        var s = SqlSplitter.Split("select 1; select 2;\nselect 3");
        Assert.Equal(new[] { "select 1;", "select 2;", "select 3" }, s.Select(x => x.Text));
    }

    [Fact]
    public void Respects_Quotes_And_Comments()
    {
        var sql = "select 'a;b', \"x;y\" -- c;d\n; /* e; /* nested; */ f */ select E'it\\'s;';";
        var s = SqlSplitter.Split(sql);
        Assert.Equal(2, s.Count);
        Assert.StartsWith("select 'a;b'", s[0].Text);
        Assert.Contains("E'it\\'s;'", s[1].Text);
    }

    [Fact]
    public void Respects_Dollar_Quotes()
    {
        var sql = "create function f() returns int as $body$ begin return 1; end; $body$ language plpgsql; select $1, $$a;b$$;";
        var s = SqlSplitter.Split(sql);
        Assert.Equal(2, s.Count);
        Assert.EndsWith("language plpgsql;", s[0].Text);
    }

    [Fact]
    public void Handles_Begin_Atomic()
    {
        var sql = "create function g(a int) returns int language sql begin atomic select case when a > 0 then 1 else 0 end; select 2; end; select 9;";
        var s = SqlSplitter.Split(sql);
        Assert.Equal(2, s.Count);
        Assert.Equal("select 9;", s[1].Text);
    }

    [Fact]
    public void Comment_Only_Script_Has_No_Statements()
    {
        Assert.Empty(SqlSplitter.Split("-- nothing\n/* here */  "));
    }

    [Fact]
    public void Statement_At_Caret()
    {
        var sql = "select 1;\n\nselect 2;";
        Assert.Equal("select 2;", SqlSplitter.AtCaret(sql, sql.Length - 2)!.Value.Text);
        Assert.Equal("select 1;", SqlSplitter.AtCaret(sql, 3)!.Value.Text);
    }

    [Theory]
    [InlineData("delete from t", true)]
    [InlineData("delete from t where id = 1", false)]
    [InlineData("update t set a = 'where'", true)]
    [InlineData("drop table x cascade", true)]
    [InlineData("select * from t", false)]
    public void Classifies_Destructive(string sql, bool destructive)
    {
        Assert.Equal(destructive, StatementClassifier.Classify(sql).IsDestructive);
    }

    [Fact]
    public void Quotes_Identifiers()
    {
        Assert.Equal("users", Ident.Quote("users"));
        Assert.Equal("\"User\"", Ident.Quote("User"));
        Assert.Equal("\"order\"", Ident.Quote("order"));
        Assert.Equal("\"a\"\"b\"", Ident.Quote("a\"b"));
        Assert.Equal("'it''s'", Ident.Literal("it's"));
    }

    [Fact]
    public void Formats_Select()
    {
        var f = SqlFormatter.Format("select a, b from t join u on u.id = t.id where a = 1 and b between 1 and 2 order by a");
        Assert.Contains("SELECT\n    a,\n    b\nFROM\n    t\n    JOIN u\n        ON u.id = t.id\nWHERE\n    a = 1\n    AND b BETWEEN 1 AND 2\nORDER BY\n    a;", f);
    }
}

public class TemporalTests
{
    [Theory]
    [InlineData("2026-10-11 00:09:18.522507+03", 2026, 10, 11, 0, 9, 18, "03:00")]
    [InlineData("2026-10-11T07:30:00Z", 2026, 10, 11, 7, 30, 0, "00:00")]
    [InlineData("2026-01-02", 2026, 1, 2, 0, 0, 0, null)]
    [InlineData("2026-01-02 23:59:59-05:30", 2026, 1, 2, 23, 59, 59, "-05:30")]
    public void Parses_Postgres_Text(string text, int y, int mo, int d, int h, int mi, int s, string? offset)
    {
        Assert.True(DbMaster.Core.Editing.Temporal.TryParse(text, out var v, out var off));
        Assert.Equal((y, mo, d, h, mi, s), (v.Year, v.Month, v.Day, v.Hour, v.Minute, v.Second));
        Assert.Equal(offset == null ? null : TimeSpan.Parse(offset.TrimStart('+')), off);
    }

    [Fact]
    public void Formats_And_Converts_Unix_Time()
    {
        var t = DbMaster.Core.Editing.Temporal.TryParse("2026-10-11 00:09:18.5+03", out var v, out var off);
        Assert.True(t);
        Assert.Equal("2026-10-11 00:09:18.5+03:00", DbMaster.Core.Editing.Temporal.Format(DbMaster.Core.Editing.TemporalKind.TimestampTz, v, off));
        Assert.Equal("2026-10-11", DbMaster.Core.Editing.Temporal.Format(DbMaster.Core.Editing.TemporalKind.Date, v));
        Assert.Equal("00:09:18.5", DbMaster.Core.Editing.Temporal.Format(DbMaster.Core.Editing.TemporalKind.Time, v));
        Assert.False(DbMaster.Core.Editing.Temporal.TryParse("not a date", out _, out _));

        var instant = DbMaster.Core.Editing.Temporal.FromUnix(1_700_000_000);
        Assert.Equal(new DateTimeOffset(2023, 11, 14, 22, 13, 20, TimeSpan.Zero), instant);
        Assert.Equal(instant, DbMaster.Core.Editing.Temporal.FromUnix(1_700_000_000_000)); // milliseconds detected
        Assert.Equal(1_700_000_000_000, DbMaster.Core.Editing.Temporal.ToUnix(instant, milliseconds: true));
        Assert.Equal(DbMaster.Core.Editing.TemporalKind.TimestampTz, DbMaster.Core.Editing.Temporal.KindOf("timestamp with time zone"));
        Assert.Equal(DbMaster.Core.Editing.TemporalKind.Timestamp, DbMaster.Core.Editing.Temporal.KindOf("timestamp without time zone"));
        Assert.Equal(DbMaster.Core.Editing.TemporalKind.Date, DbMaster.Core.Editing.Temporal.KindOf("x", 1082));
        Assert.Equal(DateTimeOffset.Parse("2026-10-10T21:09:18.5Z"), DbMaster.Core.Editing.Temporal.ToInstant(DbMaster.Core.Editing.TemporalKind.TimestampTz, "2026-10-11 00:09:18.5+03"));
    }
}
