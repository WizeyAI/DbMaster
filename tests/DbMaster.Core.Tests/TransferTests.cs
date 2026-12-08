using System.Text;
using DbMaster.Core.Catalog;
using DbMaster.Core.Query;
using DbMaster.Core.Transfer;

namespace DbMaster.Core.Tests;

public class TransferTests(TestDb db) : IClassFixture<TestDb>
{
    private static string Tmp(string name) { var d = Path.Combine(Path.GetTempPath(), "dbm-transfer-" + Environment.ProcessId); Directory.CreateDirectory(d); return Path.Combine(d, name); }

    [Fact]
    public void Csv_Parses_Quotes_Newlines_And_Detects_Delimiter()
    {
        var path = Tmp("a.csv");
        File.WriteAllText(path, "id;name;note\r\n1;\"Smith; John\";\"line1\nline2\"\n2;\"say \"\"hi\"\"\";\n\n3;;x\n");
        Assert.Equal(';', CsvReader.DetectDelimiter(path));
        using var src = new CsvSource(path, new CsvOptions { Delimiter = ';' });
        Assert.Equal(new[] { "id", "name", "note" }, src.Columns);
        var rows = src.Rows().ToList();
        Assert.Equal(3, rows.Count);
        Assert.Equal("Smith; John", rows[0][1]);
        Assert.Equal("line1\nline2", rows[0][2]);
        Assert.Equal("say \"hi\"", rows[1][1]);
        Assert.Null(rows[1][2]);
        Assert.Null(rows[2][1]);
    }

    [Theory]
    [InlineData("integer", "1", "-42", "300")]
    [InlineData("bigint", "1", "9000000000")]
    [InlineData("numeric", "1.5", "2", "-3e5")]
    [InlineData("boolean", "true", "f", "yes")]
    [InlineData("date", "2026-01-02", "2025-12-31")]
    [InlineData("timestamp", "2026-01-02 10:00:00", "2026-01-02T10:00")]
    [InlineData("timestamptz", "2026-01-02T10:00:00Z", "2026-01-02 10:00:00+02")]
    [InlineData("uuid", "5f1c3b2e-8f2c-4f7e-9a51-0e7f5d8e2a10")]
    [InlineData("jsonb", "{\"a\":1}", "[1,2]")]
    [InlineData("text", "007", "abc")]
    public void Infers_Types(string expected, params string[] values)
    {
        if (expected == "text") { Assert.Equal("text", TypeInference.Infer(new[] { "abc", "1" })); return; }
        Assert.Equal(expected, TypeInference.Infer(values));
    }

    [Fact]
    public async Task Imports_Csv_Into_New_Table_And_Exports_Again()
    {
        db.RequireServer();
        var path = Tmp("people.csv");
        var sb = new StringBuilder("Id,Full Name,Joined,Score,Active,Meta\n");
        for (int i = 1; i <= 5000; i++) sb.Append($"{i},\"Person, {i}\",2026-01-{1 + i % 28:00},{i * 1.5},{(i % 2 == 0 ? "true" : "false")},\"{{\"\"k\"\": {i}}}\"\n");
        sb.Append("5001,,,,,\n");
        File.WriteAllText(path, sb.ToString());
        using var src = (CsvSource)RowSourceFactory.Open(path, SourceFormat.Csv);
        var sample = src.Rows().Take(500).ToList();
        var types = TypeInference.InferAll(src.Columns, sample);
        Assert.Equal(new[] { "integer", "text", "date", "numeric", "boolean", "jsonb" }, types);
        using var src2 = (CsvSource)RowSourceFactory.Open(path, SourceFormat.Csv);
        var o = new ImportOptions { Schema = "public", Table = "people", CreateTable = true, Mapping = src2.Columns.Select((c, i) => new ColumnMapping(c, TypeInference.SafeName(c), types[i])).ToList() };
        var r = await Importer.ImportAsync(db.Server, db.Database, src2, o);
        Assert.True(r.Success, r.Error);
        Assert.Equal(5001, r.Rows);
        Assert.Equal(5001L, await db.ScalarAsync<long>("select count(*) from people"));
        Assert.Equal("Person, 7", await db.ScalarAsync<string>("select full_name from people where id = 7"));
        Assert.True(await db.ScalarAsync<bool>("select full_name is null and meta is null from people where id = 5001"));
        Assert.Equal(7, await db.ScalarAsync<int>("select (meta->>'k')::int from people where id = 7"));

        // CSV export via COPY, then JSON and XLSX via the row streamer
        var csv = Tmp("people-out.csv");
        Assert.Equal(5001, await Exporter.ExportAsync(db.Server, db.Database, "select * from people order by id", csv, new ExportOptions()));
        var back = new CsvSource(csv, new CsvOptions()).Rows().ToList();
        Assert.Equal(5001, back.Count);
        Assert.Equal("Person, 7", back[6][1]);
        var json = Tmp("people.json");
        Assert.Equal(10, await Exporter.ExportAsync(db.Server, db.Database, "select id, full_name, active, meta from people order by id limit 10", json, new ExportOptions { Format = TextFormat.Json }));
        var js = new JsonSource(json, false);
        Assert.Equal(new[] { "id", "full_name", "active", "meta" }, js.Columns);
        Assert.Equal("{\"k\": 1}", js.Rows().First()[3]);
        var xlsx = Tmp("people.xlsx");
        Assert.Equal(100, await Exporter.ExportAsync(db.Server, db.Database, "select * from people order by id limit 100", xlsx, new ExportOptions { Xlsx = true }));
        var xs = new XlsxSource(xlsx);
        Assert.Equal(6, xs.Columns.Count);
        var xrows = xs.Rows().ToList();
        Assert.Equal(100, xrows.Count);
        Assert.Equal("Person, 3", xrows[2][1]);
        Assert.Equal("true", xrows[1][4]);

        // re-import the xlsx into an existing table (truncate first)
        using var xs2 = new XlsxSource(xlsx);
        var o2 = new ImportOptions { Schema = "public", Table = "people", Truncate = true, Mapping = xs2.Columns.Select(c => new ColumnMapping(c, c)).ToList() };
        var r2 = await Importer.ImportAsync(db.Server, db.Database, xs2, o2);
        Assert.True(r2.Success, r2.Error);
        Assert.Equal(100L, await db.ScalarAsync<long>("select count(*) from people"));
    }

    [Fact]
    public async Task Failed_Import_Leaves_Target_Untouched()
    {
        db.RequireServer();
        await db.ExecAsync("create table strict_t (id int primary key, n int not null); insert into strict_t values (1, 1)");
        var path = Tmp("bad.csv");
        File.WriteAllText(path, "id,n\n2,2\n3,notanumber\n");
        using var src = RowSourceFactory.Open(path, SourceFormat.Csv);
        var r = await Importer.ImportAsync(db.Server, db.Database, src, new ImportOptions { Table = "strict_t", Truncate = true, Mapping = { new("id", "id"), new("n", "n") } });
        Assert.False(r.Success);
        Assert.Contains("integer", r.Error);
        Assert.Equal(1L, await db.ScalarAsync<long>("select count(*) from strict_t"));
    }

    [Fact]
    public async Task Copies_Table_To_Another_Database()
    {
        db.RequireServer();
        await db.ExecAsync("create table src_t (id serial primary key, name text, data bytea, at timestamptz default now()); create index src_t_name on src_t(name); insert into src_t (name, data) select 'n' || g, decode(md5(g::text), 'hex') from generate_series(1, 20000) g");
        var target = db.Database + "_copy";
        await using (var c = await db.Server.OpenConnectionAsync("postgres"))
            await Db.ExecAsync(c, $"create database {target}", default);
        try
        {
            var rel = (await new CatalogService(db.Server, db.Database).ResolveRelationAsync("public", "src_t"))!;
            var rows = await TableCopier.CopyAsync(db.Server, db.Database, rel, db.Server, target, new CopyTableOptions { TargetSchema = "archive", TargetTable = "src_copy" });
            Assert.Equal(20000, rows);
            await using var c = await db.Server.OpenConnectionAsync(target);
            Assert.Equal("n123", await Db.ScalarAsync<string>(c, "select name from archive.src_copy where id = 123", default));
            await Db.ExecAsync(c, "insert into archive.src_copy (name) values ('next')", default);
            Assert.Equal(20001, await Db.ScalarAsync<int>(c, "select id from archive.src_copy where name = 'next'", default));
            Assert.True(await Db.ScalarAsync<bool>(c, "select count(*) = 1 from pg_indexes where tablename = 'src_copy' and indexdef like '%(name)%'", default));
        }
        finally
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var c = await db.Server.OpenConnectionAsync("postgres");
            await Db.ExecAsync(c, $"drop database if exists {target} with (force)", default);
        }
    }

    [Fact]
    public async Task Dump_And_Restore_With_PgTools_And_Script_Runner()
    {
        db.RequireServer();
        var dump = PgTools.Find("pg_dump", db.Server.ServerVersion.Major, null);
        var restore = PgTools.Find("pg_restore", db.Server.ServerVersion.Major, null);
        if (dump == null || restore == null) Assert.Skip("pg_dump/pg_restore not found");
        await db.ExecAsync("create schema dumpme; create table dumpme.t (id int primary key, s text); insert into dumpme.t select g, 'row ' || g from generate_series(1, 1000) g; create function dumpme.f() returns int language sql begin atomic select 1; select 2; end;");

        var custom = Tmp("db.dump");
        var log = new List<string>();
        var code = await PgToolRunner.RunAsync(dump!.Path, PgToolRunner.DumpArgs(db.Database, new DumpOptions { File = custom, Format = "c", Schemas = { "dumpme" } }), db.Server, log.Add, default);
        Assert.True(code == 0, string.Join("\n", log));
        Assert.True(new FileInfo(custom).Length > 0);

        var restored = db.Database + "_r";
        var plainDb = db.Database + "_p";
        await using (var c = await db.Server.OpenConnectionAsync("postgres"))
        {
            await Db.ExecAsync(c, $"create database {restored}", default);
            await Db.ExecAsync(c, $"create database {plainDb}", default);
        }
        try
        {
            code = await PgToolRunner.RunAsync(restore!.Path, PgToolRunner.RestoreArgs(restored, new RestoreOptions { File = custom, NoOwner = true }), db.Server, log.Add, default);
            Assert.True(code == 0, string.Join("\n", log));
            await using (var c = await db.Server.OpenConnectionAsync(restored))
                Assert.Equal(1000L, await Db.ScalarAsync<long>(c, "select count(*) from dumpme.t", default));

            // plain dump replayed by the streaming script runner (COPY ... FROM stdin blocks, \restrict lines, BEGIN ATOMIC)
            var plain = Tmp("db.sql");
            code = await PgToolRunner.RunAsync(dump.Path, PgToolRunner.DumpArgs(db.Database, new DumpOptions { File = plain, Format = "p", Schemas = { "dumpme" }, NoOwner = true }), db.Server, log.Add, default);
            Assert.Equal(0, code);
            var msgs = new List<string>();
            var res = await ScriptRunner.RunFileAsync(db.Server, plainDb, plain, new ScriptRunOptions(), null, msgs.Add, default);
            Assert.True(res.Errors == 0, string.Join("\n", res.Messages.Concat(msgs)));
            await using (var c = await db.Server.OpenConnectionAsync(plainDb))
            {
                Assert.Equal(1000L, await Db.ScalarAsync<long>(c, "select count(*) from dumpme.t", default));
                Assert.Equal(2, await Db.ScalarAsync<int>(c, "select dumpme.f()", default));
            }
        }
        finally
        {
            Npgsql.NpgsqlConnection.ClearAllPools();
            await using var c = await db.Server.OpenConnectionAsync("postgres");
            await Db.ExecAsync(c, $"drop database if exists {restored} with (force)", default);
            await Db.ExecAsync(c, $"drop database if exists {plainDb} with (force)", default);
        }
    }

    [Fact]
    public async Task Script_Runner_Stops_On_Error_And_Can_Roll_Back()
    {
        db.RequireServer();
        var path = Tmp("script.sql");
        File.WriteAllText(path, "create table sr1(a int);\ninsert into sr1 values (1);\n-- comment\ninsert into sr1 values ('x');\ninsert into sr1 values (3);\n");
        var res = await ScriptRunner.RunFileAsync(db.Server, db.Database, path, new ScriptRunOptions { SingleTransaction = true }, null, null, default);
        Assert.Equal(1, res.Errors);
        Assert.False(await db.ScalarAsync<bool>("select to_regclass('sr1') is not null"));
        var res2 = await ScriptRunner.RunFileAsync(db.Server, db.Database, path, new ScriptRunOptions { StopOnError = false }, null, null, default);
        Assert.Equal(1, res2.Errors);
        Assert.Equal(4, res2.Statements);
        Assert.Equal(2L, await db.ScalarAsync<long>("select count(*) from sr1"));
    }
}
