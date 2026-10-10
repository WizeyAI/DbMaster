using DbMaster.Core.Ai;
using DbMaster.Core.Catalog;
using DbMaster.Core.Completion;

namespace DbMaster.Core.Tests;

public class AssistantTests
{
    private static SchemaCache Cache() => new()
    {
        Database = "shop", SearchPath = new() { "public" },
        Relations = new()
        {
            new CachedRelation("public", "customers", 'r', 1, new[] { new CachedColumn("id", "bigint"), new CachedColumn("email", "text") }, "People"),
            new CachedRelation("public", "orders", 'r', 2, new[] { new CachedColumn("id", "integer"), new CachedColumn("customer_id", "bigint") }, null),
            new CachedRelation("audit", "log", 'r', 3, new[] { new CachedColumn("at", "timestamptz") }, null),
        },
        ForeignKeys = new() { new ForeignKeyLink(2, new[] { "customer_id" }, 1, "public", "customers", new[] { "id" }, "orders_customer_id_fkey") },
    };

    [Fact]
    public void Schema_Context_Lists_Tables_And_Reports_Omissions()
    {
        var ctx = SqlAssistant.BuildSchemaContext(Cache());
        Assert.Equal(3, ctx.Tables);
        Assert.Contains("table public.orders", ctx.Text);
        Assert.Contains("FK (customer_id) -> public.customers (id)", ctx.Text);
        Assert.True(ctx.Text.IndexOf("public.customers") < ctx.Text.IndexOf("audit.log"), "search path tables come first");
        var small = SqlAssistant.BuildSchemaContext(Cache(), maxChars: 150);
        Assert.True(small.OmittedTables > 0);
        Assert.Contains("more tables are not listed", small.Text);
    }

    [Fact]
    public void Request_Uses_Fallbacks_Effort_And_Cached_Schema()
    {
        var p = SqlAssistant.BuildParams(new AssistantOptions("k", Effort: "high"), "count orders", SqlAssistant.BuildSchemaContext(Cache()));
        var json = p.ToString();
        Assert.Contains("claude-opus-5-5", json);
        Assert.Contains("\"fallbacks\"", json);
        Assert.Contains("\"default\"", json);
        Assert.Contains("\"high\"", json);
        Assert.Contains("ephemeral", json);
        Assert.Contains("server-side-fallback-2026-07-01", json);
    }

    [Fact]
    public void Extracts_Sql_And_Builds_Prompts()
    {
        Assert.Equal("select 1;", SqlAssistant.ExtractSql("Here:\n```sql\nselect 1;\n```\nDone."));
        Assert.Null(SqlAssistant.ExtractSql("no code"));
        Assert.Contains("ERROR: column", SqlAssistant.Prompt(AssistantTask.Fix, null, "select x", "ERROR: column x does not exist"));
        Assert.Contains("select x", SqlAssistant.Prompt(AssistantTask.Explain, null, "select x", null));
    }
}
