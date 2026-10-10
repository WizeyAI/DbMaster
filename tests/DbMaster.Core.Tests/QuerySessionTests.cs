using System.Diagnostics;
using DbMaster.Core.Query;

namespace DbMaster.Core.Tests;

public class QuerySessionTests(TestDb db) : IClassFixture<TestDb>
{
    [Fact]
    public async Task Runs_Script_With_Results_And_Messages()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        var sum = await q.ExecuteAsync("create table t1(id int primary key, name text); insert into t1 values (1,'a'),(2,null); select * from t1 order by id;", sink);
        Assert.Equal(0, sum.Errors);
        Assert.Single(sink.Results);
        var r = sink.Results[0];
        Assert.Equal(new[] { "id", "name" }, r.Columns.Select(c => c.Name));
        Assert.Equal("1", r.Rows[0][0]);
        Assert.Null(r.Rows[1][1]);
        Assert.True(r.Columns[0].TableOid > 0);
        Assert.Equal((short)1, r.Columns[0].ColumnAttnum);
    }

    [Fact]
    public async Task Maps_Error_Position_To_Script()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        var script = "select 1;\nselect nosuchcol from pg_class;";
        await q.ExecuteAsync(script, sink, new ExecOptions { ScriptOffset = 100 });
        var err = sink.Messages.Single(m => m.Level == MessageLevel.Error);
        Assert.Equal(100 + script.IndexOf("nosuchcol"), err.ScriptPosition);
        Assert.Equal("42703", err.SqlState);
    }

    [Fact]
    public async Task Cancels_Quickly()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        using var cts = new CancellationTokenSource();
        var sink = new CollectingSink();
        var task = q.ExecuteAsync("select pg_sleep(30)", sink, null, cts.Token);
        await Task.Delay(300);
        var sw = Stopwatch.StartNew();
        cts.Cancel();
        var sum = await task;
        sw.Stop();
        Assert.True(sum.Cancelled);
        Assert.True(sw.ElapsedMilliseconds < 1000, $"cancel took {sw.ElapsedMilliseconds} ms");
        // connection still usable
        var s2 = new CollectingSink();
        await q.ExecuteAsync("select 42", s2);
        Assert.Equal("42", s2.Results[0].Rows[0][0]);
    }

    [Fact]
    public async Task Manual_Transaction_Mode()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server) { AutoCommit = false };
        await q.ExecuteAsync("create table tx1(a int)", new CollectingSink());
        Assert.Equal(TxState.InTransaction, q.TxState);
        await q.RollbackAsync();
        Assert.Equal(TxState.Idle, q.TxState);
        var exists = await db.ScalarAsync<bool>("select to_regclass('tx1') is not null");
        Assert.False(exists);
        await q.ExecuteAsync("select 1/0", new CollectingSink());
        Assert.Equal(TxState.Failed, q.TxState);
        await q.RollbackAsync();
        Assert.Equal(TxState.Idle, q.TxState);
    }

    [Fact]
    public async Task Streams_Large_Result_With_Limit()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        var sw = Stopwatch.StartNew();
        await q.ExecuteAsync("select g, md5(g::text), now() from generate_series(1, 2000000) g", sink, new ExecOptions { MaxRows = 200_000 });
        sw.Stop();
        Assert.Equal(200_000, sink.Results[0].Rows.Count);
        Assert.True(sink.Results[0].Truncated);
        Assert.True(sw.ElapsedMilliseconds < 5000, $"took {sw.ElapsedMilliseconds} ms");
        var s2 = new CollectingSink();
        await q.ExecuteAsync("select 'still alive'", s2);
        Assert.Equal("still alive", s2.Results[0].Rows[0][0]);
    }

    [Fact]
    public async Task Text_Mode_Handles_Exotic_Types()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        await q.ExecuteAsync("select 'infinity'::timestamptz, '{1,2}'::int[], '(1,2)'::point, '1 day'::interval, 'NaN'::numeric, '\\x00ff'::bytea, '{\"a\":1}'::jsonb, 123.4500::numeric(10,4)", sink);
        var row = sink.Results[0].Rows[0];
        Assert.Equal("infinity", row[0]);
        Assert.Equal("{1,2}", row[1]);
        Assert.Equal("(1,2)", row[2]);
        Assert.Equal("1 day", row[3]);
        Assert.Equal("NaN", row[4]);
        Assert.Equal("\\x00ff", row[5]);
        Assert.Equal("{\"a\": 1}", row[6]);
        Assert.Equal("123.4500", row[7]);
    }

    [Fact]
    public async Task Notices_Are_Reported()
    {
        db.RequireServer();
        await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        await q.ExecuteAsync("do $$ begin raise notice 'hello %', 1; end $$;", sink);
        Assert.Contains(sink.Messages, m => m.Text.Contains("hello 1"));
    }
}
