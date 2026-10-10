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
