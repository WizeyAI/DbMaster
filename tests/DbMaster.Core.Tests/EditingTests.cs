using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Editing;

namespace DbMaster.Core.Tests;

public class EditingTests(TestDb db) : IClassFixture<TestDb>
{
    private static readonly EditColumn[] Cols =
    {
        new("id", "integer"), new("name", "text"), new("price", "numeric(10,2)"), new("tags", "text[]"), new("created", "timestamp with time zone"),
    };

    private async Task<Npgsql.NpgsqlConnection> ConnAsync() => await db.Server.OpenConnectionAsync(db.Database);

    [Fact]
    public async Task Insert_Update_Delete_With_Returning()
    {
        db.RequireServer();
        await db.ExecAsync("create table ed1 (id serial primary key, name text not null, price numeric(10,2), tags text[], created timestamptz default now())");
        var id = new RowIdentity(new[] { "id" }, false);
        var ins = new RowChange { Kind = ChangeKind.Insert };
        ins.Values["name"] = "it's \"quoted\"";
        ins.Values["price"] = "12.5";
        ins.Values["tags"] = "{a,b}";
        ins.Values["created"] = ChangeSet.Default;
        var stmts = ChangeSet.BuildStatements("public.ed1", Cols, id, new[] { ins });
        Assert.Contains("DEFAULT", stmts[0]);
        await using (var c = await ConnAsync())
        {
            var r = await ChangeSet.ApplyAsync(c, stmts);
            Assert.True(r.Success, r.Error);
            Assert.Equal("1", r.Returned[0]![0]);
            Assert.Equal("12.50", r.Returned[0]![2]);
            Assert.NotNull(r.Returned[0]![4]);
        }
        var upd = new RowChange { Kind = ChangeKind.Update };
        upd.Key["id"] = "1";
        upd.Values["price"] = null;
        upd.Values["name"] = "renamed";
        await using (var c = await ConnAsync())
            Assert.True((await ChangeSet.ApplyAsync(c, ChangeSet.BuildStatements("public.ed1", Cols, id, new[] { upd }))).Success);
        Assert.Equal("renamed", await db.ScalarAsync<string>("select name from ed1 where id = 1"));
        Assert.True(await db.ScalarAsync<bool>("select price is null from ed1 where id = 1"));

        // Missing row => whole change set rolls back
        var ins2 = new RowChange { Kind = ChangeKind.Insert };
        ins2.Values["name"] = "should roll back";
        var ghost = new RowChange { Kind = ChangeKind.Delete };
        ghost.Key["id"] = "999";
        await using (var c = await ConnAsync())
        {
            var r = await ChangeSet.ApplyAsync(c, ChangeSet.BuildStatements("public.ed1", Cols, id, new[] { ins2, ghost }));
            Assert.False(r.Success);
            Assert.Contains("not found", r.Error);
        }
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from ed1"));

        var del = new RowChange { Kind = ChangeKind.Delete };
        del.Key["id"] = "1";
        await using (var c = await ConnAsync())
            Assert.True((await ChangeSet.ApplyAsync(c, ChangeSet.BuildStatements("public.ed1", Cols, id, new[] { del }))).Success);
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from ed1"));
    }

    [Fact]
    public async Task Ctid_Identity_For_Keyless_Table()
    {
        db.RequireServer();
        await db.ExecAsync("create table ed2 (a text, b int); insert into ed2 values ('x', 1), ('x', 1)");
        var ctid = await db.ScalarAsync<string>("select ctid::text from ed2 limit 1");
        var upd = new RowChange { Kind = ChangeKind.Update };
        upd.Key["ctid"] = ctid;
        upd.Values["b"] = "2";
        await using var c = await ConnAsync();
        var r = await ChangeSet.ApplyAsync(c, ChangeSet.BuildStatements("public.ed2", new[] { new EditColumn("a", "text"), new EditColumn("b", "integer") }, RowIdentity.Ctid, new[] { upd }));
        Assert.True(r.Success, r.Error);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from ed2 where b = 2"));
    }

    [Fact]
    public async Task Create_And_Alter_Table_Via_Diff()
    {
        db.RequireServer();
        var t = new TableDef
        {
            Schema = "public", Name = "designer1", Comment = "made by designer",
            Columns =
            {
                new ColumnDef { Name = "id", Type = "bigint", Identity = "a", PrimaryKey = true, NotNull = true },
                new ColumnDef { Name = "title", Type = "varchar(100)", NotNull = true, Comment = "the title" },
                new ColumnDef { Name = "qty", Type = "integer", Default = "0" },
                new ColumnDef { Name = "obsolete", Type = "text" },
            },
            Checks = { "qty >= 0" },
        };
        var create = DdlBuilder.CreateTable(t);
        var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, create);
        Assert.True(r.Success, r.Error + "\n" + create);

        var cat = new CatalogService(db.Server, db.Database);
        var obj = (await cat.ResolveRelationAsync("public", "designer1"))!;
        var before = await DdlExecutor.LoadTableDefAsync(cat, obj);
        Assert.Equal("made by designer", before.Comment);
        var cols = before.Columns.ToList();
        cols[1] = cols[1] with { Name = "headline", Type = "text", NotNull = false, Comment = "renamed" };
        cols[2] = cols[2] with { Default = "1", NotNull = true };
        cols.RemoveAt(3);
        cols.Add(new ColumnDef { Name = "price", Type = "numeric(10,2)", Default = "0" });
        var after = before with { Name = "designer2", Columns = cols, Comment = "renamed table" };
        var alters = DdlBuilder.AlterTable(before, after);
        var script = string.Join(";\n", alters) + ";";
        var r2 = await DdlExecutor.ExecuteAsync(db.Server, db.Database, script);
        Assert.True(r2.Success, r2.Error + "\n" + script);

        var obj2 = (await cat.ResolveRelationAsync("public", "designer2"))!;
        var now = await DdlExecutor.LoadTableDefAsync(cat, obj2);
        Assert.Equal(new[] { "id", "headline", "qty", "price" }, now.Columns.Select(c => c.Name));
        Assert.Equal("text", now.Columns[1].Type);
        Assert.False(now.Columns[1].NotNull);
        Assert.Equal("renamed", now.Columns[1].Comment);
        Assert.True(now.Columns[2].NotNull);
        Assert.Equal("1", now.Columns[2].Default);
        Assert.Equal("renamed table", now.Comment);
        Assert.Empty(DdlBuilder.AlterTable(now, now));
    }

    [Fact]
    public async Task Builders_Produce_Valid_Sql()
    {
        db.RequireServer();
        var role = db.Role + "_b";
        var scripts = new[]
        {
            DdlBuilder.CreateSchema("b1", null, "builder schema"),
            DdlBuilder.CreateTable(new TableDef { Schema = "b1", Name = "parent", Columns = { new ColumnDef { Name = "id", Type = "int", PrimaryKey = true } } }),
            DdlBuilder.CreateTable(new TableDef { Schema = "b1", Name = "child", Columns = { new ColumnDef { Name = "id", Type = "int", PrimaryKey = true }, new ColumnDef { Name = "pid", Type = "int" }, new ColumnDef { Name = "code", Type = "text" } } }),
            DdlBuilder.AddForeignKey("b1.child", new ForeignKeyDef { Name = "child_parent_fk", Columns = { "pid" }, RefTable = "b1.parent", RefColumns = { "id" }, OnDelete = "CASCADE" }),
            DdlBuilder.AddUnique("b1.child", "child_code_uq", new[] { "code" }),
            DdlBuilder.AddCheck("b1.child", "child_code_ck", "length(code) > 0", notValid: true),
            DdlBuilder.ValidateConstraint("b1.child", "child_code_ck"),
            DdlBuilder.CreateIndex(new IndexDef { Name = "child_pid_idx", Table = "b1.child", Keys = { "pid DESC NULLS LAST" }, Include = { "code" }, Where = "pid is not null" }),
            DdlBuilder.CreateSequence(new SequenceDef { Schema = "b1", Name = "seq1", Start = 100, Increment = 10 }),
            DdlBuilder.AlterSequence(new SequenceDef { Schema = "b1", Name = "seq1", Increment = 5, Cache = 10 }, 500),
            DdlBuilder.CreateView("b1.v1", "select * from b1.child;", true, false, "LOCAL"),
            DdlBuilder.CreateView("b1.mv1", "select count(*) from b1.child", false, true),
            DdlBuilder.CreateEnum("b1.mood", new[] { "sad", "ok" }),
            DdlBuilder.AddEnumValue("b1.mood", "happy", after: "ok"),
            DdlBuilder.CreateDomain("b1.positive", "integer", true, "1", "VALUE > 0"),
            DdlBuilder.CreateFunctionTemplate("b1", "trg_fn").Replace("RETURNS void", "RETURNS trigger").Replace("-- body", "RETURN NEW;"),
            DdlBuilder.CreateTrigger(new TriggerDef { Name = "child_trg", Table = "b1.child", Timing = "BEFORE", Events = { "INSERT", "UPDATE" }, UpdateColumns = { "code" }, Function = "b1.trg_fn" }),
            DdlBuilder.CreatePolicy(new PolicyDef { Name = "p1", Table = "b1.child", Command = "SELECT", Using = "true" }),
            DdlBuilder.SetRowLevelSecurity("b1.child", true, false),
            DdlBuilder.CreateRole(new RoleDef { Name = role, Login = false, Comment = "builder role" }),
            DdlBuilder.Grant(new DbObject(ObjectKind.Table, "b1", "child", 0), new[] { "SELECT", "UPDATE" }, role, false),
            DdlBuilder.Grant(new DbObject(ObjectKind.Table, "b1", "child", 0), new[] { "SELECT" }, role, false, new[] { "code" }),
            DdlBuilder.Revoke(new DbObject(ObjectKind.Table, "b1", "child", 0), new[] { "UPDATE" }, role, false),
            DdlBuilder.GrantAllInSchema("b1", "TABLES", new[] { "SELECT" }, role),
            DdlBuilder.DefaultPrivileges("b1", null, "TABLES", new[] { "SELECT" }, role),
            DdlBuilder.Comment(new DbObject(ObjectKind.Column, "b1", "code", 0) { ParentName = "child" }, "the code"),
            DdlBuilder.Comment(new DbObject(ObjectKind.Function, "b1", "trg_fn", 0) { Arguments = "" }, "fn"),
            DdlBuilder.Rename(new DbObject(ObjectKind.Column, "b1", "code", 0) { ParentName = "child" }, "code2"),
            DdlBuilder.Rename(new DbObject(ObjectKind.Trigger, "b1", "child_trg", 0) { ParentName = "child" }, "child_trg2"),
            DdlBuilder.SetTriggerEnabled(new DbObject(ObjectKind.Trigger, "b1", "child_trg2", 0) { ParentName = "child" }, false),
            DdlBuilder.Rename(new DbObject(ObjectKind.Index, "b1", "child_pid_idx", 0), "child_pid_idx2"),
            DdlBuilder.Rename(new DbObject(ObjectKind.View, "b1", "v1", 0), "v2"),
            DdlBuilder.RefreshMaterializedView(new DbObject(ObjectKind.MaterializedView, "b1", "mv1", 0), false),
            DdlBuilder.ChangeOwner(new DbObject(ObjectKind.Table, "b1", "parent", 0), role),
            DdlBuilder.Truncate(new[] { new DbObject(ObjectKind.Table, "b1", "parent", 0) }, true, true),
            DdlBuilder.Drop(new DbObject(ObjectKind.Policy, "b1", "p1", 0) { ParentName = "child" }, false),
            DdlBuilder.Drop(new DbObject(ObjectKind.Constraint, "b1", "child_code_uq", 0) { ParentName = "child" }, false),
            DdlBuilder.Drop(new DbObject(ObjectKind.Function, "b1", "trg_fn", 0) { Arguments = "" }, true),
            DdlBuilder.Drop(new DbObject(ObjectKind.Schema, "", "b1", 0), true),
            DdlBuilder.Drop(new DbObject(ObjectKind.Role, "", role, 0), false),
        };
        foreach (var s in scripts)
        {
            var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, s);
            Assert.True(r.Success, s + "\n=> " + r.Error);
        }
        var r2 = await DdlExecutor.ExecuteAsync(db.Server, db.Database, "create database " + db.Database + "_x;");
        Assert.True(r2.Success, r2.Error);
        var r3 = await DdlExecutor.ExecuteAsync(db.Server, "postgres", DdlBuilder.Drop(new DbObject(ObjectKind.Database, "", db.Database + "_x", 0), false, force: true));
        Assert.True(r3.Success, r3.Error);
    }

    [Fact]
    public async Task Failed_Script_Rolls_Back()
    {
        db.RequireServer();
        var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, "create table rb1 (a int); create table rb1 (a int);");
        Assert.False(r.Success);
        Assert.False(await db.ScalarAsync<bool>("select to_regclass('rb1') is not null"));
    }
    [Fact]
    public async Task Insert_Into_Generated_Always_Identity()
    {
        db.RequireServer();
        await db.ExecAsync("create schema if not exists ed_s; create table ed_s.\"New Table\" (id bigint generated always as identity primary key, name text, created_at timestamptz default now())");
        var cols = new[] { new EditColumn("id", "bigint", false, true), new EditColumn("name", "text"), new EditColumn("created_at", "timestamp with time zone") };
        var key = new RowIdentity(new[] { "id" }, false);
        RowChange Row(string? id, string name)
        {
            var r = new RowChange { Kind = ChangeKind.Insert };
            r.Values["id"] = id ?? ChangeSet.Default;
            r.Values["name"] = name;
            r.Values["created_at"] = ChangeSet.Default;
            return r;
        }
        // a typed id overrides the identity; a defaulted one does not, and must not collide afterwards
        var stmts = ChangeSet.BuildStatements("ed_s.\"New Table\"", cols, key, new[] { Row(null, "auto"), Row("5", "typed"), Row(null, "after") });
        Assert.DoesNotContain("OVERRIDING", stmts[0]);
        Assert.Contains("OVERRIDING SYSTEM VALUE", stmts[1]);
        Assert.DoesNotContain("\"id\"", stmts[2].Split('\n')[0]);
        await using var c = await db.Server.OpenConnectionAsync(db.Database);
        var r = await ChangeSet.ApplyAsync(c, stmts);
        Assert.True(r.Success, r.Error);
        Assert.Equal(new[] { "1", "5", "6" }, r.Returned.Select(x => x![0]));
        Assert.Equal("typed", r.Returned[1]![1]);
        Assert.NotNull(r.Returned[1]![2]); // default created_at came back too
    }
}
