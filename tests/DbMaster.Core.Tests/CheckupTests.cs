using System.Globalization;
using DbMaster.Core.Admin;
using DbMaster.Core.Catalog;
using DbMaster.Core.Completion;
using DbMaster.Core.Ddl;
using DbMaster.Core.Editing;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using DbMaster.Core.Transfer;

namespace DbMaster.Core.Tests;

/// <summary>Regression tests for defects found in the full code checkup.</summary>
public class CheckupSqlTests
{
    [Fact]
    public void Formatter_Keeps_Semicolon_Out_Of_Trailing_Line_Comment()
    {
        var f = SqlFormatter.Format("select 1 -- c\n;\nselect 2;");
        Assert.Contains("-- c\n;", f);
        Assert.DoesNotContain("-- c;", f);
        Assert.Equal(2, SqlSplitter.Split(f).Count);
    }

    [Fact]
    public void Formatter_Keeps_Comment_After_Last_Statement()
    {
        Assert.EndsWith("-- trailing", SqlFormatter.Format("select 1; -- trailing"));
    }

    [Fact]
    public void Statement_At_Caret_Start_Of_Next_Statement()
    {
        var sql = "select 1;\nselect 2;";
        Assert.Equal("select 2;", SqlSplitter.AtCaret(sql, 10)!.Value.Text);
        Assert.Equal("select 1;", SqlSplitter.AtCaret(sql, 9)!.Value.Text);
    }

    [Theory]
    [InlineData("explain analyze delete from t", true, StatementKind.Dml)]
    [InlineData("explain (analyze, buffers) update t set a = 1", true, StatementKind.Dml)]
    [InlineData("explain delete from t", false, StatementKind.Query)]
    [InlineData("with d as (delete from t returning *) select * from d", false, StatementKind.Dml)]
    [InlineData("delete from t /* where */", true, StatementKind.Dml)]
    [InlineData("update t set x = (select max(y) from u where u.id = t.id)", true, StatementKind.Dml)]
    [InlineData("delete from \"where\"", true, StatementKind.Dml)]
    [InlineData("delete from t where id in (select id from u)", false, StatementKind.Dml)]
    public void Classifies_Executed_And_Hidden_Writes(string sql, bool destructive, StatementKind kind)
    {
        var info = StatementClassifier.Classify(sql);
        Assert.Equal(kind, info.Kind);
        Assert.Equal(destructive, info.IsDestructive);
    }

    [Theory]
    [InlineData("commit and chain", TxEffect.Begin)]
    [InlineData("rollback and chain", TxEffect.Begin)]
    [InlineData("commit prepared 'x'", TxEffect.None)]
    [InlineData("prepare transaction 'x'", TxEffect.Commit)]
    [InlineData("prepare p as select 1", TxEffect.None)]
    [InlineData("commit", TxEffect.Commit)]
    public void Transaction_Effects(string sql, TxEffect tx) => Assert.Equal(tx, StatementClassifier.Classify(sql).Tx);

    [Theory]
    [InlineData("discard all")]
    [InlineData("alter table p detach partition p1 concurrently")]
    public void Cannot_Run_In_Transaction(string sql) => Assert.True(StatementClassifier.CannotRunInTransaction(sql));

    [Theory]
    [InlineData("select U&'d\\0061t' as x", "U&'d\\0061t'")]
    [InlineData("select B'1010'", "B'1010'")]
    [InlineData("select X'FF', 1", "X'FF'")]
    [InlineData("select N'text'", "N'text'")]
    public void Lexer_Reads_Prefixed_Strings_As_One_Token(string sql, string literal)
    {
        var t = SqlLexer.Tokenize(sql).Single(x => x.Kind == TokenKind.String);
        Assert.Equal(literal, t.Text);
        Assert.Contains(literal, SqlFormatter.Format(sql));
    }

    [Fact]
    public void Unquote_Strips_One_Quote_At_Each_End()
    {
        var toks = SqlLexer.Tokenize("\"x\"\"\" \"\"\"\" \"a\"\"b\"").Where(t => t.Kind == TokenKind.QuotedIdent).ToList();
        Assert.Equal(new[] { "x\"", "\"", "a\"b" }, toks.Select(SqlLexer.Unquote));
    }

    [Fact]
    public void Dollar_Quote_Handles_Body_Ending_In_Dollar()
    {
        Assert.Equal("$q$abc$$q$", Ident.DollarQuote("abc$"));
    }

    [Theory]
    [InlineData("public.orders", "public", "orders")]
    [InlineData("Sales.Orders", "sales", "orders")]
    [InlineData("\"My Schema\".\"T\"", "My Schema", "T")]
    [InlineData("\"we\"\"ird\"", null, "we\"ird")]
    [InlineData("t", null, "t")]
    public void Parses_Qualified_Names(string text, string? schema, string name)
    {
        Assert.True(Ident.TryParseQualified(text, out var s, out var n));
        Assert.Equal((schema, name), (s, n));
    }

    [Theory]
    [InlineData("a.b.c")]
    [InlineData("\"unterminated")]
    [InlineData("a.")]
    public void Rejects_Malformed_Qualified_Names(string text) => Assert.False(Ident.TryParseQualified(text, out _, out _));

    [Fact]
    public void Table_Refs_Skip_Function_Arguments_In_From()
    {
        var refs = CompletionEngine.ParseTableRefs("select * from generate_series(1,3) with ordinality as g(n, i), orders o where o.id = g.n", null);
        Assert.Equal(new[] { "generate_series", "orders" }, refs.Select(r => r.Name));
        Assert.Equal(new[] { "g", "o" }, refs.Select(r => r.Alias));
        var insert = CompletionEngine.ParseTableRefs("insert into orders (customer_id, ", null);
        Assert.Equal("orders", insert.Single().Name);
    }

    [Fact]
    public void Type_Inference_Keeps_Leading_Zeros_As_Text()
    {
        Assert.Equal("text", TypeInference.Infer(new[] { "02134", "00042" }));
        Assert.Equal("integer", TypeInference.Infer(new[] { "0", "42", "-7" }));
        Assert.Equal("numeric", TypeInference.Infer(new[] { "0.5", "1" }));
    }

    [Fact]
    public void Temporal_Rejects_Odd_Input_Without_Throwing()
    {
        Assert.False(Temporal.TryParse("٢٠٢٦-١٠-١١", out _, out _));
        Assert.False(Temporal.TryFromUnix(long.MaxValue, out _));
        Assert.True(Temporal.TryFromUnix(1_700_000_000, out var ok));
        Assert.Equal(2023, ok.Year);
        Assert.Equal(TemporalKind.None, Temporal.KindOf("timestamp with time zone[]"));
        Assert.True(Temporal.TryParse("10:00:00+03", out var t, out var off));
        Assert.Equal("10:00:00+03:00", Temporal.Format(TemporalKind.Time, t, off));
        Assert.Equal("10:00:00", Temporal.Format(TemporalKind.Time, t));
    }

    [Fact]
    public void Numbers_In_Ddl_Are_Culture_Independent()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            var sv = (CultureInfo)CultureInfo.GetCultureInfo("sv-SE").Clone();
            sv.NumberFormat.NegativeSign = "−"; // what ICU gives on Windows
            CultureInfo.CurrentCulture = sv;
            Assert.Contains("CONNECTION LIMIT -1", DdlBuilder.CreateRole(new RoleDef { Name = "r" }));
            var seq = DdlBuilder.CreateSequence(new SequenceDef { Name = "s", Increment = -1, Min = -100, Max = -1, Start = -1 });
            Assert.Contains("INCREMENT BY -1", seq);
            Assert.Contains("MINVALUE -100", seq);
            Assert.DoesNotContain("−", seq);
            Assert.Contains("FROM ('2026-01-01') TO ('2026-02-01')", PartitionSql.MonthlyPartitions("p", "public", "p", new DateOnly(2026, 1, 1), 1)[0]);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Alter_Role_Mentions_Only_What_Changed()
    {
        var current = new RoleDef { Name = "app", Login = true, Superuser = false, ConnectionLimit = -1, Comment = "c" };
        var sql = DdlBuilder.AlterRole(current with { ConnectionLimit = 5 }, current);
        Assert.Equal("ALTER ROLE app WITH\n    CONNECTION LIMIT 5;", sql);
        Assert.Equal("-- Nothing changed.", DdlBuilder.AlterRole(current, current));
        var pw = DdlBuilder.AlterRole(current with { Password = "s3cret", Superuser = true }, current);
        Assert.Contains("SUPERUSER", pw);
        Assert.Contains("PASSWORD 's3cret'", pw);
        Assert.DoesNotContain("NOLOGIN", pw);
        Assert.DoesNotContain("LOGIN\n", pw);
        Assert.Contains("VALID UNTIL 'infinity'", DdlBuilder.AlterRole(current with { ValidUntil = null }, current with { ValidUntil = "2030-01-01" }));
    }

    [Fact]
    public void Column_Collation_Is_Quoted()
    {
        Assert.Contains("COLLATE \"C\"", DdlBuilder.ColumnSql(new ColumnDef { Name = "n", Type = "text", Collation = "C" }, false));
        Assert.Contains("COLLATE \"en-US-x-icu\"", DdlBuilder.ColumnSql(new ColumnDef { Name = "n", Type = "text", Collation = "en-US-x-icu" }, false));
        Assert.Contains("COLLATE pg_catalog.\"C\"", DdlBuilder.ColumnSql(new ColumnDef { Name = "n", Type = "text", Collation = "pg_catalog.\"C\"" }, false));
    }

    [Fact]
    public void Reindex_Concurrently_Syntax_Depends_On_Version()
    {
        var o = new MaintenanceOptions { Operation = "REINDEX", Concurrently = true, Verbose = false };
        Assert.Equal("REINDEX (CONCURRENTLY) TABLE t;", AdminService.MaintenanceSql(o, "TABLE t", 140000));
        Assert.Equal("REINDEX TABLE CONCURRENTLY t;", AdminService.MaintenanceSql(o, "TABLE t", 130000));
    }
}

public class CheckupDbTests(TestDb db) : IClassFixture<TestDb>
{
    [Fact]
    public async Task Partition_Ddl_Declares_Local_Constraints_Before_The_Bound()
    {
        db.RequireServer();
        await db.ExecAsync(@"create table pk_parent (id bigint, at date not null, primary key (id, at)) partition by range (at);
create table pk_2026 partition of pk_parent for values from ('2026-01-01') to ('2027-01-01');
alter table pk_2026 add constraint pk_2026_pos check (id > 0);");
        var cat = new CatalogService(db.Server, db.Database);
        var gen = new DdlGenerator(cat);
        var part = (await cat.ResolveRelationAsync("public", "pk_2026"))!;
        var ddl = await gen.GenerateAsync(part);
        Assert.True(ddl.Contains("CONSTRAINT pk_2026_pos CHECK (id > 0)\n)\n    FOR VALUES"), ddl);
        Assert.DoesNotContain("PRIMARY KEY", ddl); // inherited from the parent
        await db.ExecAsync("drop table pk_2026");
        await db.ExecAsync(ddl); // the generated DDL must be valid
        Assert.True(await db.ScalarAsync<bool>("select to_regclass('pk_2026') is not null"));
    }

    [Fact]
    public async Task Copies_Rows_Into_An_Existing_Table_And_Survives_A_Bad_Index()
    {
        db.RequireServer();
        await db.ExecAsync(@"create table cp_src (id serial primary key, n int, name text collate ""C"");
insert into cp_src (n, name) select g, 'n' || g from generate_series(1, 500) g;
create index cp_src_expr on cp_src (lower(name));
create table cp_dst (id bigint primary key, n bigint, name varchar(20));");
        var rel = (await new CatalogService(db.Server, db.Database).ResolveRelationAsync("public", "cp_src"))!;
        var rows = await TableCopier.CopyAsync(db.Server, db.Database, rel, db.Server, db.Database, new CopyTableOptions { TargetSchema = "public", TargetTable = "cp_dst", CreateTable = false });
        Assert.Equal(500, rows);
        Assert.Equal("n123", await db.ScalarAsync<string>("select name from cp_dst where id = 123"));
        // with CreateTable the collation must be quoted and the expression index copied
        rows = await TableCopier.CopyAsync(db.Server, db.Database, rel, db.Server, db.Database, new CopyTableOptions { TargetSchema = "archive", TargetTable = "cp_copy" });
        Assert.Equal(500, rows);
        Assert.True(await db.ScalarAsync<bool>("select count(*) = 1 from pg_indexes where schemaname = 'archive' and tablename = 'cp_copy' and indexdef like '%lower(name)%'"));
        Assert.Equal("C", await db.ScalarAsync<string>("select collation_name from information_schema.columns where table_schema = 'archive' and table_name = 'cp_copy' and column_name = 'name'"));
    }

    [Fact]
    public async Task Script_Runner_Continues_After_A_Failed_Copy()
    {
        db.RequireServer();
        var path = Path.Combine(Path.GetTempPath(), "dbm-checkup-" + Environment.ProcessId + ".sql");
        File.WriteAllText(path, "create table sc1 (a int primary key);\nCOPY sc1 (a) FROM stdin;\n1\n1\n\\.\n\ncreate table sc2 (b int);\ninsert into sc2 values (1);\n");
        var res = await ScriptRunner.RunFileAsync(db.Server, db.Database, path, new ScriptRunOptions { StopOnError = false }, null, null, default);
        Assert.Equal(1, res.Errors);
        Assert.Equal(4, res.Statements);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from sc2"));
    }

    [Fact]
    public async Task Schema_Compare_Does_Not_Restart_Sequences()
    {
        db.RequireServer();
        await db.ExecAsync("create schema sq; create sequence sq.s cache 1; select nextval('sq.s'); select nextval('sq.s');");
        var target = db.Database + "_sq";
        await using (var c = await db.Server.OpenConnectionAsync("postgres")) await Db.ExecAsync(c, $"create database {target}", default);
        try
        {
            await using (var c = await db.Server.OpenConnectionAsync(target))
                foreach (var st in new[] { "create schema sq", "create sequence sq.s cache 10", "select nextval('sq.s')" })
                    await Db.ExecAsync(c, st, default);
            var src = await Analysis.SchemaCompare.SnapshotAsync(db.Server, db.Database, new[] { "sq" });
            var tgt = await Analysis.SchemaCompare.SnapshotAsync(db.Server, target, new[] { "sq" });
            var diffs = Analysis.SchemaCompare.Compare(src, tgt);
            var seq = Assert.Single(diffs, d => d.Source?.Kind == "Sequence");
            var sql = string.Join("\n", seq.Steps.Select(s => s.Sql));
            Assert.Contains("ALTER SEQUENCE sq.s", sql);
            Assert.DoesNotContain("RESTART", sql);
        }
        finally
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var c = await db.Server.OpenConnectionAsync("postgres");
            await Db.ExecAsync(c, $"drop database if exists {target} with (force)", default);
        }
    }

    [Fact]
    public async Task Apply_Reports_A_Broken_Connection_Instead_Of_Throwing()
    {
        db.RequireServer();
        await db.ExecAsync("create table ap1 (id int primary key, v text)");
        await using var conn = await db.Server.OpenConnectionAsync(db.Database);
        var pid = await Db.ScalarAsync<int>(conn, "select pg_backend_pid()", default);
        await db.ExecAsync($"select pg_terminate_backend({pid})"); // the server drops the connection under the editor
        var r = await ChangeSet.ApplyAsync(conn, new[] { "INSERT INTO ap1 VALUES (1, 'x')" });
        Assert.False(r.Success);
        Assert.NotNull(r.Error);
    }
}
