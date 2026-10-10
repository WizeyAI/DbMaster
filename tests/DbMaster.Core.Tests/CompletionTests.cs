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
