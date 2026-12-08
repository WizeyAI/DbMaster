using DbMaster.Core.Admin;
using DbMaster.Core.Analysis;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Tests;

public class AnalysisTests(TestDb db) : IClassFixture<TestDb>, IAsyncLifetime
{
    private bool _seeded;

    public async ValueTask InitializeAsync()
    {
        if (!db.Available || _seeded) return;
        if (await db.ScalarAsync<int>("select count(*)::int from pg_namespace where nspname = 'shop'") == 0)
            await db.ExecAsync(SampleSchema.Sql(db.Role));
        _seeded = true;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private async Task RunOn(string database, string sql)
    {
        await using var c = await db.Server.OpenConnectionAsync(database);
        foreach (var st in SqlSplitter.Split(sql))
        {
            await using var cmd = new NpgsqlCommand(st.Text, c);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    private async Task<List<string?[]>> Rows(string sql)
    {
        await using var q = new QuerySession(db.Server, db.Database);
        var sink = new CollectingSink();
        var s = await q.ExecuteAsync(sql, sink);
        Assert.True(s.Errors == 0, string.Join("\n", sink.Messages.Select(m => m.Text)) + "\n" + sql);
        return sink.Results.Count > 0 ? sink.Results[0].Rows : new();
    }

    [Fact]
    public async Task Explain_Parses_Analyzed_Plan()
    {
        db.RequireServer();
        await db.ExecAsync("insert into shop.customers (email, name) select 'c' || g || '@x.io', 'n' || g from generate_series(1, 300) g on conflict do nothing");
        var json = (await Rows("explain (analyze, buffers, format json) select c.name, count(*) from shop.customers c left join shop.orders o on o.customer_id = c.id group by c.name order by 2 desc"))[0][0]!;
        var plan = ExplainPlan.Parse(json);
        Assert.True(plan.Analyzed);
        Assert.NotNull(plan.ExecutionMs);
        var nodes = plan.Nodes.ToList();
        Assert.True(nodes.Count >= 3);
        Assert.Contains(nodes, n => n.Relation == "customers");
        Assert.All(nodes, n => Assert.True(n.ExclusiveMs >= 0));
        Assert.InRange(nodes.Sum(n => n.ExclusivePercent), 90, 110);
        Assert.NotNull(plan.Insights());

        var est = ExplainPlan.Parse((await Rows("explain (format json) select * from shop.orders where id = 1"))[0][0]!);
        Assert.False(est.Analyzed);
        Assert.True(est.Root.TotalCost > 0);
    }

    [Fact]
    public async Task ErModel_Loads_And_Lays_Out()
    {
        db.RequireServer();
        var m = await ErModel.LoadAsync(db.Server, db.Database, new[] { "shop" });
        Assert.Contains(m.Tables, t => t.Name == "customers");
        var orders = m.Tables.Single(t => t.Name == "orders");
        var customers = m.Tables.Single(t => t.Name == "customers");
        Assert.Contains(m.Relations, r => r.FromTable == orders.Oid && r.ToTable == customers.Oid);
        Assert.Contains(customers.Columns, c => c.Name == "id" && c.IsPk);
        var layout = m.Layout();
        Assert.Equal(m.Tables.Count, layout.Count);
        Assert.True(layout[customers.Oid].col < layout[orders.Oid].col, "referenced table is placed left of the referencing table");

        var focused = await ErModel.LoadAsync(db.Server, db.Database, new[] { "shop" }, new[] { orders.Oid });
        Assert.Equal(2, focused.Tables.Count);
    }

    [Fact]
    public async Task SchemaCompare_Migration_RoundTrips()
    {
        db.RequireServer();
        var target = db.Database + "_cmp";
        await RunOn("postgres", $"drop database if exists {target}");
        await RunOn("postgres", $"create database {target}");
        try
        {
            var sql = SampleSchema.Sql(db.Role)
                .Replace($"create role {db.Role} nologin;", "")
                .Replace("('new', 'paid', 'shipped')", "('new', 'paid')")
                .Replace("where status <> 'shipped'", "where status <> 'paid'");
            await RunOn(target, sql);
            await RunOn(target, """
                drop table shop.orders cascade;
                alter table shop.customers drop column meta;
                alter table shop.customers add column legacy int;
                alter table shop.customers alter column name drop default;
                create or replace function shop.add(a int, b int default 1) returns int language sql immutable as $$ select a + b + 0 $$;
                create table shop.legacy (x int primary key);
                """);

            var src = await SchemaCompare.SnapshotAsync(db.Server, db.Database, new[] { "shop" });
            var tgt = await SchemaCompare.SnapshotAsync(db.Server, target, new[] { "shop" });
            var diffs = SchemaCompare.Compare(src, tgt);
            Assert.Contains(diffs, d => d.Kind == "Table" && d.Name == "shop.orders" && d.Status == DiffStatus.OnlyInSource);
            Assert.Contains(diffs, d => d.Kind == "Table" && d.Name == "shop.legacy" && d.Status == DiffStatus.OnlyInTarget);
            Assert.Contains(diffs, d => d.Kind == "Table" && d.Name == "shop.customers" && d.Status == DiffStatus.Different);
            Assert.Contains(diffs, d => d.Kind == "Function" && d.Status == DiffStatus.Different);
            Assert.Contains(diffs, d => d.Kind == "Type" && d.Name == "shop.order_status" && d.Status == DiffStatus.Different);
            Assert.Contains(diffs, d => d.Kind == "Index" && d.Status == DiffStatus.OnlyInSource);
            Assert.DoesNotContain(diffs, d => d.Kind == "Table" && d.Name == "shop.events");

            var script = SchemaCompare.MigrationScript(diffs, db.Database, target);
            Assert.Contains("DROP TABLE shop.legacy;", script);
            Assert.Contains("ADD COLUMN meta jsonb", script);
            Assert.Contains("DROP COLUMN legacy", script);
            Assert.Contains("ADD VALUE IF NOT EXISTS 'shipped' AFTER 'paid'", script);
            await RunOn(target, script);

            var after = SchemaCompare.Compare(src, await SchemaCompare.SnapshotAsync(db.Server, target, new[] { "shop" }));
            Assert.True(after.Count == 0, "Remaining differences:\n" + string.Join("\n", after.Select(d => $"{d.Status} {d.Kind} {d.Name}\n  src: {d.Source?.Definition}\n  tgt: {d.Target?.Definition}")));
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await RunOn("postgres", $"drop database if exists {target} with (force)");
        }
    }

    [Fact]
    public async Task DataCompare_Finds_And_Syncs_Differences()
    {
        db.RequireServer();
        await db.ExecAsync("""
            create table dc_src (id int primary key, name text, qty int, note text);
            create table dc_tgt (id int primary key, name text, qty int, extra text);
            insert into dc_src select g, 'n' || g, g, 'x' from generate_series(1, 1000) g;
            insert into dc_tgt select g, 'n' || g, g, 'keep' from generate_series(1, 1000) g;
            update dc_tgt set qty = -1 where id in (5, 6);
            update dc_tgt set name = null where id = 7;
            delete from dc_tgt where id between 900 and 909;
            insert into dc_tgt values (5000, 'stale', 0, null), (5001, 'it''s', 1, null);
            """);
        var s = new DataTableRef(db.Server, db.Database, "public", "dc_src");
        var t = new DataTableRef(db.Server, db.Database, "public", "dc_tgt");
        var r = await DataCompare.CompareAsync(s, t);
        Assert.Equal(new[] { "id" }, r.KeyColumns);
        Assert.Equal(new[] { "id", "name", "qty" }, r.Columns);
        Assert.Equal(3, r.Different.Count);
        Assert.Equal(10, r.OnlyInSource.Count);
        Assert.Equal(2, r.OnlyInTarget.Count);
        Assert.Equal(987, r.Identical);
        var row5 = r.Rows.Single(x => x.Key[0] == "5");
        Assert.Equal(new HashSet<int> { 2 }, row5.Changed);

        var sw = new StringWriter();
        var n = await DataCompare.WriteScriptAsync(r, sw);
        Assert.Equal(15, n);
        Assert.Contains("DELETE FROM public.dc_tgt WHERE id = '5001';", sw.ToString());
        Assert.Contains("UPDATE public.dc_tgt SET qty = '5' WHERE id = '5';", sw.ToString());

        Assert.Equal(15, await DataCompare.ApplyAsync(r));
        var again = await DataCompare.CompareAsync(s, t);
        Assert.Equal(1000, again.Identical);
        Assert.Equal(0, again.Different.Count + again.OnlyInSource.Count + again.OnlyInTarget.Count);
        Assert.Equal("keep", await db.ScalarAsync<string>("select extra from dc_tgt where id = 5"));
    }

    [Fact]
    public async Task MockData_Fills_Tables_With_Valid_Rows()
    {
        db.RequireServer();
        await db.ExecAsync("create table mock_parent (id int generated always as identity primary key, code text unique not null, email text, price numeric(6,2) check (price > 0), born date, flag boolean, kind shop.order_status)");
        await db.ExecAsync("create table mock_child (id bigserial primary key, parent_id int not null references mock_parent(id), qty smallint, title varchar(10), payload jsonb, created_at timestamptz default now())");
        var plan = await MockData.PlanAsync(db.Server, db.Database, "public", "mock_parent");
        Assert.Equal(MockKind.Default, plan.Single(c => c.Name == "id").Kind);
        Assert.Equal(MockKind.Email, plan.Single(c => c.Name == "email").Kind);
        Assert.Equal(MockKind.Values, plan.Single(c => c.Name == "kind").Kind);
        Assert.True(plan.Single(c => c.Name == "code").Unique);
        var res = await MockData.InsertAsync(db.Server, db.Database, "public", "mock_parent", plan, 500);
        Assert.True(res.Success, res.Error);
        Assert.Equal(500, await db.ScalarAsync<long>("select count(*) from mock_parent"));

        var child = await MockData.PlanAsync(db.Server, db.Database, "public", "mock_child");
        Assert.Equal(MockKind.ForeignKey, child.Single(c => c.Name == "parent_id").Kind);
        Assert.Equal(500, child.Single(c => c.Name == "parent_id").Values.Count);
        Assert.Equal(MockKind.Default, child.Single(c => c.Name == "created_at").Kind);
        res = await MockData.InsertAsync(db.Server, db.Database, "public", "mock_child", child, 2000);
        Assert.True(res.Success, res.Error);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from mock_child where length(title) > 10"));

        // Same seed, same rows.
        Assert.Equal(MockData.Generate(plan, 5, 7).Select(r => string.Join("|", r)), MockData.Generate(plan, 5, 7).Select(r => string.Join("|", r)));
    }

    [Fact]
    public async Task QueryBuilder_Generates_Runnable_Sql()
    {
        db.RequireServer();
        var cat = new CatalogService(db.Server, db.Database);
        var fks = await cat.ListForeignKeysAsync();
        var cust = (await cat.ResolveRelationAsync("shop", "customers"))!;
        var ord = (await cat.ResolveRelationAsync("shop", "orders"))!;
        var qb = new QueryBuilderModel();
        var c = qb.AddTable(cust.Oid, "shop", "customers", new[] { "id", "name", "email" }, fks);
        var o = qb.AddTable(ord.Oid, "shop", "orders", new[] { "id", "customer_id", "total" }, fks);
        Assert.Single(qb.Joins);
        qb.Joins[0].Kind = "LEFT JOIN";
        qb.Columns.Add(new QbColumn { Table = c, Column = "name", Sort = "ASC" });
        qb.Columns.Add(new QbColumn { Table = o, Column = "id", Aggregate = "COUNT", Alias = "orders" });
        qb.Columns.Add(new QbColumn { Table = o, Column = "total", Aggregate = "SUM", Sort = "DESC" });
        qb.Filters.Add(new QbFilter { Table = c, Column = "email", Operator = "LIKE", Value = "%@%" });
        qb.Filters.Add(new QbFilter { Table = c, Column = "id", Operator = "IN", Value = "1, 2, 3" });
        var sql = qb.ToSql();
        Assert.Contains("LEFT JOIN shop.orders o ON c.id = o.customer_id", sql);
        Assert.Contains("GROUP BY c.name", sql);
        Assert.Contains("c.id IN (1, 2, 3)", sql);
        Assert.Contains("ORDER BY c.name, sum(o.total) DESC", sql);
        await Rows(sql);

        var o2 = qb.AddTable(ord.Oid, "shop", "orders", new[] { "id" }, fks);
        Assert.Equal("o2", o2.Alias);
        qb.RemoveTable(o2);
        Assert.Equal(2, qb.Tables.Count);
    }

    [Fact]
    public async Task Notify_Listener_Receives_Messages()
    {
        db.RequireServer();
        await using var l = await NotifyListener.StartAsync(db.Server, db.Database);
        var got = new TaskCompletionSource<NotifyMessage>();
        l.Received += m => { if (m.Channel == "dbm events") got.TrySetResult(m); };
        await l.ListenAsync("dbm events");
        Assert.Contains("dbm events", l.Channels);
        await db.ExecAsync("select pg_notify('dbm events', 'hello')");
        var msg = await got.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hello", msg.Payload);

        var own = new TaskCompletionSource<NotifyMessage>();
        l.Received += m => { if (m.Payload == "self") own.TrySetResult(m); };
        var sent = await l.NotifyAsync("dbm events", "self");
        Assert.True(sent.Sent);
        Assert.Equal(l.BackendPid, (await own.Task.WaitAsync(TimeSpan.FromSeconds(10))).Pid);
        await l.UnlistenAsync("dbm events");
        Assert.Empty(l.Channels);
    }

    [Fact]
    public async Task LargeObjects_Import_List_Read_Unlink()
    {
        db.RequireServer();
        var path = Path.Combine(Path.GetTempPath(), $"dbm_lo_{Guid.NewGuid():N}.bin");
        var bytes = Enumerable.Range(0, 70_000).Select(i => (byte)(i % 251)).ToArray();
        await File.WriteAllBytesAsync(path, bytes);
        try
        {
            var oid = await LargeObjects.ImportAsync(db.Server, db.Database, path, "test blob");
            var list = await LargeObjects.ListAsync(db.Server, db.Database);
            var info = list.Single(x => x.Oid == oid);
            Assert.Equal(bytes.Length, info.SizeBytes);
            Assert.Equal("test blob", info.Comment);
            Assert.Equal(bytes, await LargeObjects.ReadAsync(db.Server, db.Database, oid));
            await LargeObjects.UnlinkAsync(db.Server, db.Database, new[] { oid });
            Assert.DoesNotContain(await LargeObjects.ListAsync(db.Server, db.Database), x => x.Oid == oid);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public async Task Partitions_Create_Detach_Attach()
    {
        db.RequireServer();
        Assert.Equal("'a', 'b c', 10, MINVALUE, 'x'::text", PartitionSql.ValueList("a, b c, 10, minvalue, 'x'::text"));
        var parent = "shop.events";
        var create = PartitionSql.MonthlyPartitions(parent, "shop", "events_m", new DateOnly(2027, 1, 15), 2);
        Assert.Contains("FOR VALUES FROM ('2027-01-01') TO ('2027-02-01')", create[0]);
        foreach (var s in create) await db.ExecAsync(s);
        await db.ExecAsync(PartitionSql.CreatePartition(parent, "shop", "events_def", PartitionSql.Bound(PartitionBoundKind.Default)));
        var cat = new CatalogService(db.Server, db.Database);
        var events = (await cat.ResolveRelationAsync("shop", "events"))!;
        Assert.Equal(4, (await cat.ListPartitionsAsync(events.Oid)).Count);
        await db.ExecAsync(PartitionSql.Detach(parent, "shop.events_m_2027_02", concurrently: false));
        Assert.Equal(3, (await cat.ListPartitionsAsync(events.Oid)).Count);
        await db.ExecAsync(PartitionSql.Attach(parent, "shop.events_m_2027_02", PartitionSql.Bound(PartitionBoundKind.Range, "'2027-02-01'", "'2027-03-01'")));
        Assert.Equal(4, (await cat.ListPartitionsAsync(events.Oid)).Count);

        Assert.Equal("CREATE SERVER remote\n    FOREIGN DATA WRAPPER postgres_fdw OPTIONS (host '10.0.0.1', dbname 'app');",
            PartitionSql.CreateServer("remote", "postgres_fdw", new Dictionary<string, string> { ["host"] = "10.0.0.1", ["port"] = "", ["dbname"] = "app" }));
        Assert.Contains("LIMIT TO (a, \"B\")", PartitionSql.ImportForeignSchema("public", "remote", "local", new[] { "a", "B" }));
    }
}
