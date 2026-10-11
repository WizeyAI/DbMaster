using DbMaster.Core.Completion;
using DbMaster.Core.Query;

namespace DbMaster.Core.Tests;

public class CompletionTests(TestDb db) : IClassFixture<TestDb>, IAsyncLifetime
{
    private SchemaCache _cache = null!;

    public async ValueTask InitializeAsync()
    {
        if (!db.Available) return;
                await using var q = new QuerySession(db.Server);
        await q.ExecuteAsync(SampleSchema.Sql(db.Role), new CollectingSink());
        await db.ExecAsync("set search_path = public; alter database " + db.Database + " set search_path = shop, public");
        DbMaster.Core.Tests.TestDbExt.ClearPools();
        _cache = await SchemaCache.LoadAsync(db.Server, db.Database);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private CompletionResult At(string sqlWithCaret)
    {
        var caret = sqlWithCaret.IndexOf('|');
        var sql = sqlWithCaret.Remove(caret, 1);
        return CompletionEngine.Complete(sql, caret, _cache);
    }

    [Fact]
    public async Task Fingerprint_Changes_On_Ddl_Only()
    {
        db.RequireServer();
        async Task<string> Fp() => await SchemaCache.FingerprintAsync(db.Server, db.Database);
        var before = await Fp();
        Assert.False(string.IsNullOrEmpty(_cache.Fingerprint));

        // data changes, statistics and temp tables are not schema changes
        await db.ExecAsync("insert into shop.customers(name, email) values ('fp', 'fp@example.com'); analyze shop.customers; delete from shop.customers where email = 'fp@example.com'");
        await using (var c = await db.Server.OpenConnectionAsync(db.Database))
        {
            await using (var cmd = new Npgsql.NpgsqlCommand("create temp table scratch(a int, b text)", c)) await cmd.ExecuteNonQueryAsync();
            Assert.Equal(before, await Fp());
        }

        await db.ExecAsync("create table public.fp_probe(id int)");
        var created = await Fp();
        Assert.NotEqual(before, created);
        await db.ExecAsync("alter table public.fp_probe add column note text");
        var altered = await Fp();
        Assert.NotEqual(created, altered);
        await db.ExecAsync("comment on table public.fp_probe is 'probe'");
        var commented = await Fp();
        Assert.NotEqual(altered, commented);
        await db.ExecAsync("alter table public.fp_probe rename to fp_probe2");
        Assert.NotEqual(commented, await Fp());

        var reloaded = await SchemaCache.LoadAsync(db.Server, db.Database);
        Assert.Equal(await Fp(), reloaded.Fingerprint);
        Assert.Contains(reloaded.Relations, r => r.Name == "fp_probe2" && r.Columns.Any(c => c.Name == "note"));
        await db.ExecAsync("drop table public.fp_probe2");
    }

    [Fact]
    public void Suggests_Date_Values_After_Comparing_A_Date_Column()
    {
        db.RequireServer();
        var r = At("select * from shop.customers c where c.created_at >= |");
        Assert.Equal(CompletionKind.Picker, r.Items[0].Kind);
        Assert.Equal(CompletionEngine.PickDate, r.Items[0].InsertText);
        Assert.Contains(r.Items, i => i.Label == "now()");
        Assert.Contains(r.Items, i => i.Label == "now() - interval '7 days'");
        Assert.Contains(r.Items, i => i.Kind == CompletionKind.Column); // the usual items are still there

        r = At("select * from shop.customers where created_at between | ");
        Assert.Equal(CompletionKind.Picker, r.Items[0].Kind);
        r = At("select * from shop.customers where created_at between now() - interval '1 day' and |");
        Assert.Equal(CompletionKind.Picker, r.Items[0].Kind);
        r = At("select * from shop.customers where created_at = no|");
        Assert.Equal("now()", r.Items[0].Label);

        // ids are integers but not times: no date helpers
        r = At("select * from shop.customers where id = |");
        Assert.DoesNotContain(r.Items, i => i.Kind == CompletionKind.Picker);
        Assert.True(CompletionEngine.LooksLikeTime("created_ts"));
        Assert.True(CompletionEngine.LooksLikeTime("open_time"));
        Assert.False(CompletionEngine.LooksLikeTime("customer_id"));
        Assert.False(CompletionEngine.LooksLikeTime("total"));
    }

    [Fact]
    public void Suggests_Tables_After_From()
    {
        db.RequireServer();
        var r = At("select * from cust|");
        Assert.Equal("customers", r.Items[0].Label);
        Assert.Equal(14, r.ReplaceStart);
        Assert.Equal(4, r.ReplaceLength);
    }

    [Fact]
    public void Suggests_Columns_For_Alias()
    {
        db.RequireServer();
        var r = At("select o.| from orders o");
        Assert.Contains(r.Items, i => i.Label == "customer_id" && i.Kind == CompletionKind.Column);
        Assert.DoesNotContain(r.Items, i => i.Kind == CompletionKind.Keyword);
    }

    [Fact]
    public void Suggests_Columns_In_Where()
    {
        db.RequireServer();
        var r = At("select * from shop.customers c where em|");
        Assert.Equal("email", r.Items[0].Label);
    }

    [Fact]
    public void Suggests_Fk_Join()
    {
        db.RequireServer();
        var r = At("select * from customers c join |");
        var join = r.Items.First();
        Assert.Equal(CompletionKind.Join, join.Kind);
        Assert.Equal("orders o ON o.customer_id = c.id", join.InsertText);
    }

    [Fact]
    public void Suggests_Schema_Objects()
    {
        db.RequireServer();
        var r = At("select * from shop.|");
        Assert.Contains(r.Items, i => i.Label == "order_summary");
        Assert.Contains(r.Items, i => i.Label == "add" && i.Kind == CompletionKind.Function);
    }

    [Fact]
    public void Suggests_Insert_Columns()
    {
        db.RequireServer();
        var r = At("insert into orders (customer_id, |");
        Assert.All(r.Items, i => Assert.Equal(CompletionKind.Column, i.Kind));
        Assert.Contains(r.Items, i => i.Label == "status");
    }

    [Fact]
    public void Suggests_Types_After_Cast()
    {
        db.RequireServer();
        var r = At("select '1'::int|");
        Assert.Contains(r.Items.Take(5), i => i.Label == "integer");
    }

    [Fact]
    public void Parses_Table_Refs()
    {
        db.RequireServer();
        var refs = CompletionEngine.ParseTableRefs("select * from shop.orders as o, customers c left join order_summary s on true where 1=1", _cache);
        Assert.Equal(new[] { "o", "c", "s" }, refs.Select(r => r.Handle));
        Assert.All(refs, r => Assert.NotNull(r.Relation));
    }
}
