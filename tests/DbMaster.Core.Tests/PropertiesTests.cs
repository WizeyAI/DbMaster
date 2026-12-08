using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Sql;

namespace DbMaster.Core.Tests;

public class PropertiesTests(TestDb db) : IClassFixture<TestDb>
{
    [Fact]
    public void Database_Alter_Only_Touches_What_Changed_In_Order()
    {
        var old = new DatabaseProps { Name = "sales", Owner = "postgres", Tablespace = "pg_default", ConnectionLimit = -1, AllowConnections = true };
        Assert.Equal("", PropertiesSql.AlterDatabase(old, old));
        var sql = PropertiesSql.AlterDatabase(old, old with { Name = "Sales 2026", Tablespace = "fast", ConnectionLimit = 20, Comment = "it's ours" });
        Assert.Equal(
            "ALTER DATABASE sales RENAME TO \"Sales 2026\";\n" +
            "ALTER DATABASE \"Sales 2026\" WITH CONNECTION LIMIT 20;\n" +
            "ALTER DATABASE \"Sales 2026\" SET TABLESPACE fast;\n" +
            "COMMENT ON DATABASE \"Sales 2026\" IS 'it''s ours';", sql);
        Assert.True(PropertiesSql.NeedsExclusiveAccess(old, old with { Tablespace = "fast" }));
        Assert.False(PropertiesSql.NeedsExclusiveAccess(old, old with { ConnectionLimit = 5 }));
        // moving a database's tablespace cannot run inside a transaction block
        Assert.True(StatementClassifier.CannotRunInTransaction("ALTER DATABASE \"Sales 2026\" SET TABLESPACE fast;"));
        Assert.False(StatementClassifier.CannotRunInTransaction("ALTER DATABASE sales WITH CONNECTION LIMIT 20;"));
    }

    [Fact]
    public void Tablespace_Create_And_Alter_Sql()
    {
        var t = new TablespaceProps
        {
            Name = "fast ssd", Owner = "app", Location = @"D:\pg\fast",
            Options = new Dictionary<string, string> { ["random_page_cost"] = "1.1", ["seq_page_cost"] = "1; drop table x" },
            Comment = "NVMe",
        };
        Assert.Equal("CREATE TABLESPACE \"fast ssd\"\n    OWNER app\n    LOCATION 'D:\\pg\\fast'\n    WITH (random_page_cost = 1.1);\nCOMMENT ON TABLESPACE \"fast ssd\" IS 'NVMe';",
            PropertiesSql.CreateTablespace(t));
        var old = t with { Options = new Dictionary<string, string> { ["random_page_cost"] = "1.1", ["effective_io_concurrency"] = "200" } };
        var now = old with { Name = "nvme", Options = new Dictionary<string, string> { ["random_page_cost"] = "1.05" }, Comment = null };
        Assert.Equal(
            "ALTER TABLESPACE \"fast ssd\" RENAME TO nvme;\n" +
            "ALTER TABLESPACE nvme SET (random_page_cost = 1.05);\n" +
            "ALTER TABLESPACE nvme RESET (effective_io_concurrency);\n" +
            "COMMENT ON TABLESPACE nvme IS NULL;", PropertiesSql.AlterTablespace(old, now));
    }

    [Fact]
    public async Task Database_Properties_Round_Trip()
    {
        db.RequireServer();
        var name = "dbm_props_" + Guid.NewGuid().ToString("N")[..8];
        await db.ExecAsync($"create database {name}");
        var renamed = name + "_x";
        try
        {
            var old = await PropertiesSql.LoadDatabaseAsync(db.Server, db.Database, name);
            Assert.Equal("pg_default", old.Tablespace);
            var sql = PropertiesSql.AlterDatabase(old, old with { Name = renamed, ConnectionLimit = 7, AllowConnections = false, Comment = "props test" });
            var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, sql);
            Assert.True(r.Success, r.Error);
            var now = await PropertiesSql.LoadDatabaseAsync(db.Server, db.Database, renamed);
            Assert.Equal((7, false, "props test"), (now.ConnectionLimit, now.AllowConnections, now.Comment));
            // SET TABLESPACE to the one it already uses is a no-op the server accepts outside a transaction
            r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, $"ALTER DATABASE {renamed} SET TABLESPACE pg_default;\nCOMMENT ON DATABASE {renamed} IS NULL;");
            Assert.True(r.Success, r.Error);
        }
        finally
        {
            await db.ExecAsync($"drop database if exists {name}");
            await db.ExecAsync($"drop database if exists {renamed}");
        }
    }

    [Fact]
    public async Task Tablespace_Options_Round_Trip()
    {
        db.RequireServer();
        var old = await PropertiesSql.LoadTablespaceAsync(db.Server, db.Database, "pg_default");
        try
        {
            var set = PropertiesSql.AlterTablespace(old, old with { Options = new Dictionary<string, string> { ["random_page_cost"] = "1.1" } });
            Assert.True((await DdlExecutor.ExecuteAsync(db.Server, db.Database, set)).Success);
            var now = await PropertiesSql.LoadTablespaceAsync(db.Server, db.Database, "pg_default");
            Assert.Equal("1.1", now.Options["random_page_cost"]);
            Assert.Contains("pg_default", await PropertiesSql.ListTablespaceNamesAsync(db.Server, db.Database));
        }
        finally
        {
            await db.ExecAsync("alter tablespace pg_default reset (random_page_cost)");
        }
    }

    [Fact]
    public async Task Object_Properties_Rename_Move_Comment_And_Tablespace()
    {
        db.RequireServer();
        await db.ExecAsync("create schema if not exists props_a; create schema if not exists props_b; create table props_a.t1(id int primary key, v text); create index t1_v on props_a.t1(v)");
        var cat = new CatalogService(db.Server, db.Database);
        var t1 = (await cat.ListRelationsAsync("props_a")).Single(r => r.Name == "t1");
        var old = await PropertiesSql.LoadObjectAsync(cat, t1);
        Assert.Equal("", old.Tablespace); // database default
        Assert.False(string.IsNullOrEmpty(old.Owner));

        var sql = PropertiesSql.AlterObject(t1, old, old with { Name = "t2", Schema = "props_b", Comment = "moved", Tablespace = "pg_default" }, "pg_default");
        Assert.Equal(
            "ALTER TABLE props_a.t1 RENAME TO t2;\n" +
            "ALTER TABLE props_a.t2 SET SCHEMA props_b;\n" +
            "ALTER TABLE props_b.t2 SET TABLESPACE pg_default;\n" +
            "COMMENT ON TABLE props_b.t2 IS 'moved';", sql);
        var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, sql);
        Assert.True(r.Success, r.Error);
        var t2 = (await cat.ListRelationsAsync("props_b")).Single(x => x.Name == "t2");
        var now = await PropertiesSql.LoadObjectAsync(cat, t2);
        Assert.Equal("moved", now.Comment);

        var idx = (await cat.ListIndexesAsync(t2.Oid)).Single(i => i.Name == "t1_v");
        var io = new DbObject(ObjectKind.Index, "props_b", idx.Name, idx.Oid) { ParentName = "t2" };
        var iold = await PropertiesSql.LoadObjectAsync(cat, io);
        var isql = PropertiesSql.AlterObject(io, iold, iold with { Name = "t2_v", Comment = "by value" });
        Assert.DoesNotContain("OWNER", isql); // indexes follow their table's owner
        Assert.True((await DdlExecutor.ExecuteAsync(db.Server, db.Database, isql)).Success);
        Assert.Contains(await cat.ListIndexesAsync(t2.Oid), i => i.Name == "t2_v" && i.Comment == "by value");
    }

    [Fact]
    public async Task Partition_Tree_Includes_Sub_Partitions()
    {
        db.RequireServer();
        await db.ExecAsync(@"
create table events (id bigint, at date not null, region text not null) partition by range (at);
create table events_2025 partition of events for values from ('2025-01-01') to ('2026-01-01');
create table events_2026 partition of events for values from ('2026-01-01') to ('2027-01-01') partition by list (region);
create table events_2026_eu partition of events_2026 for values in ('eu');
create table events_2026_us partition of events_2026 for values in ('us');");
        var cat = new CatalogService(db.Server, db.Database);
        var root = (await cat.ListRelationsAsync("public")).Single(r => r.Name == "events");
        Assert.Equal(ObjectKind.PartitionedTable, root.Kind);
        var tree = await cat.ListPartitionTreeAsync(root.Oid);
        Assert.Equal(new[] { "events_2025", "events_2026", "events_2026_eu", "events_2026_us" }, tree.Select(p => p.Name));
        Assert.Equal(new[] { 1, 1, 2, 2 }, tree.Select(p => p.Level));
        Assert.True(tree[1].IsPartitioned);
        Assert.Equal("LIST (region)", tree[1].PartitionKey);
        Assert.Equal("events_2026", tree[2].Parent);
        Assert.Contains("'eu'", tree[2].Bound);
        Assert.Equal("RANGE (at)", await cat.PartitionKeyAsync(root.Oid));
        // the table list shows only the root; partitions live under it
        Assert.DoesNotContain(await cat.ListRelationsAsync("public"), r => r.Name.StartsWith("events_"));
    }
}
