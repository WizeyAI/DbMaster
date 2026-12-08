using DbMaster.Core.Catalog;
using DbMaster.Core.Query;

namespace DbMaster.Core.Tests;

public class CatalogTests(TestDb db) : IClassFixture<TestDb>, IAsyncLifetime
{
    private CatalogService Cat => new(db.Server, db.Database);

    public async ValueTask InitializeAsync()
    {
        if (!db.Available) return;
        if (await db.ScalarAsync<bool>("select exists(select 1 from pg_namespace where nspname='shop')")) return;
                await using var q = new QuerySession(db.Server);
        var sink = new CollectingSink();
        var sum = await q.ExecuteAsync(SampleSchema.Sql(db.Role), sink);
        Assert.True(sum.Errors == 0, string.Join("\n", sink.Messages.Select(m => m.Text)));
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    [Fact]
    public async Task Lists_All_Object_Types()
    {
        db.RequireServer();
        var cat = Cat;
        Assert.Contains(await cat.ListDatabasesAsync(), d => d.Name == db.Database);
        Assert.Contains(await cat.ListSchemasAsync(false), s => s.Name == "shop");
        var rels = await cat.ListRelationsAsync("shop");
        Assert.Contains(rels, r => r.Name == "customers" && r.Kind == ObjectKind.Table);
        Assert.Contains(rels, r => r.Name == "order_summary" && r.Kind == ObjectKind.View);
        Assert.Contains(rels, r => r.Name == "order_totals" && r.Kind == ObjectKind.MaterializedView);
        Assert.Contains(rels, r => r.Name == "events" && r.Kind == ObjectKind.PartitionedTable);
        Assert.DoesNotContain(rels, r => r.Name == "events_2026");
        var routines = await cat.ListRoutinesAsync("shop");
        Assert.Contains(routines, r => r.Name == "touch" && r.Kind == ObjectKind.TriggerFunction);
        Assert.Contains(routines, r => r.Name == "noop" && r.Kind == ObjectKind.Procedure);
        Assert.Contains(routines, r => r.Name == "add" && r.Arguments == "a integer, b integer");
        Assert.Contains(await cat.ListSequencesAsync("shop"), s => s.Name == "invoice_seq");
        var types = await cat.ListTypesAsync("shop");
        Assert.Contains(types, t => t.Name == "order_status" && t.Kind == ObjectKind.Enum);
        Assert.Contains(types, t => t.Name == "email" && t.Kind == ObjectKind.Domain);
        Assert.Contains(types, t => t.Name == "money_pair" && t.Kind == ObjectKind.Composite);
        Assert.Contains(await cat.ListRolesAsync(), r => r.Name == db.Role);
        Assert.NotEmpty(await cat.ListExtensionsAsync());
        Assert.NotEmpty(await cat.ListLanguagesAsync());

        var orders = rels.Single(r => r.Name == "orders");
        var cols = await cat.ListColumnsAsync(orders.Oid);
        Assert.Equal(new[] { "id", "customer_id", "status", "total", "total_x2", "note" }, cols.Select(c => c.Name));
        Assert.True(cols[0].IsPrimaryKey);
        Assert.True(cols[1].IsForeignKey);
        Assert.Equal("new, paid, shipped", cols[2].EnumValues);
        Assert.Equal("s", cols[4].Generated);
        Assert.Equal("C", cols[5].Collation);
        Assert.Contains(await cat.ListIndexesAsync(orders.Oid), i => i.Name == "orders_customer_idx" && !i.IsConstraint);
        Assert.Contains(await cat.ListConstraintsAsync(orders.Oid), k => k.Type == 'f' && k.RefTable == "shop.customers");
        Assert.Single(await cat.ListTriggersAsync(orders.Oid));
        var customers = rels.Single(r => r.Name == "customers");
        Assert.Single(await cat.ListPoliciesAsync(customers.Oid));
        Assert.Contains(await cat.ListReferencingForeignKeysAsync(customers.Oid), k => k.RefTable == "shop.orders");
        Assert.Contains(await cat.ListTablePrivilegesAsync(customers.Oid), p => p.Grantee == db.Role && p.Privilege == "SELECT");
        Assert.Single(await cat.ListPartitionsAsync(rels.Single(r => r.Name == "events").Oid));
        Assert.NotEmpty(await cat.ListDependenciesAsync(1259, orders.Oid));
        Assert.Contains(await cat.ListDependentObjectsAsync(1259, customers.Oid), d => d.Contains("order_summary"));
        Assert.Contains(await cat.GetTableStatsAsync(customers.Oid), s => s.Key == "Total size");
        Assert.Equal(new[] { "id" }, await cat.FindRowKeyAsync(customers.Oid));
        Assert.NotEmpty(await cat.ListForeignKeysAsync());
    }

    [Fact]
    public async Task Generates_Ddl_For_Every_Kind()
    {
        db.RequireServer();
        var cat = Cat;
        var gen = new DdlGenerator(cat);
        var all = new List<DbObject>();
        all.AddRange(await cat.ListRelationsAsync("shop"));
        all.AddRange(await cat.ListRoutinesAsync("shop"));
        all.AddRange(await cat.ListSequencesAsync("shop"));
        all.AddRange(await cat.ListTypesAsync("shop"));
        all.AddRange((await cat.ListSchemasAsync(false)).Where(s => s.Name == "shop"));
        all.AddRange((await cat.ListRolesAsync()).Where(r => r.Name == db.Role));
        all.AddRange(await cat.ListExtensionsAsync());
        all.Add(new DbObject(ObjectKind.Database, "", db.Database, 0));
        foreach (var o in all)
        {
            var ddl = await gen.GenerateAsync(o);
            Assert.False(string.IsNullOrWhiteSpace(ddl), o.Kind + " " + o.Name);
            Assert.DoesNotContain("not available", ddl);
        }
        var cust = await gen.GenerateAsync(all.Single(o => o.Name == "customers"));
        Assert.Contains("GENERATED ALWAYS AS IDENTITY", cust);
        Assert.Contains("COMMENT ON COLUMN shop.customers.email IS 'Login email';", cust);
        Assert.Contains("CREATE POLICY own_rows ON shop.customers", cust);
        Assert.Contains("GRANT SELECT ON TABLE shop.customers TO " + db.Role + ";", cust);
        var part = await gen.GenerateAsync(new DbObject(ObjectKind.Table, "shop", "events_2026", (await cat.ResolveRelationAsync("shop", "events_2026"))!.Oid));
        Assert.Contains("PARTITION OF shop.events", part);
    }

    [Fact]
    public async Task Table_Ddl_Round_Trips()
    {
        db.RequireServer();
        var cat = Cat;
        var gen = new DdlGenerator(cat);
        await db.ExecAsync("create table shop.rt (id int generated by default as identity (start with 10 increment by 2) primary key, a text not null default 'x' check (length(a) < 50), b numeric(5,2), c int references shop.orders(id), unique (a, b)); create index rt_b on shop.rt (b desc nulls last); comment on table shop.rt is 'round trip';");
        var o = (await cat.ResolveRelationAsync("shop", "rt"))!;
        var opt = new DdlOptions { IncludePrivileges = false };
        var ddl1 = await gen.GenerateAsync(o, opt);
        await db.ExecAsync("drop table shop.rt");
        await using (var q = new QuerySession(db.Server))
        {
            var sink = new CollectingSink();
            var s = await q.ExecuteAsync(ddl1, sink);
            Assert.True(s.Errors == 0, ddl1 + "\n" + string.Join("\n", sink.Messages.Select(m => m.Text)));
        }
        var o2 = (await cat.ResolveRelationAsync("shop", "rt"))!;
        var ddl2 = await gen.GenerateAsync(o2, opt);
        Assert.Equal(ddl1, ddl2);
        await db.ExecAsync("drop table shop.rt");
    }
}
