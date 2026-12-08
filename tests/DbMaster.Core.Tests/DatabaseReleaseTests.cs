using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using Npgsql;

namespace DbMaster.Core.Tests;

/// <summary>
/// RENAME / DROP DATABASE must not fail because this app itself is still connected to the database
/// (idle pooled connections, an idle query or table tab).
/// </summary>
public class DatabaseReleaseTests(TestDb db) : IClassFixture<TestDb>
{
    [Theory]
    [InlineData("ALTER DATABASE \"TestDB\" RENAME TO \"X\";", "TestDB")]
    [InlineData("alter database testdb rename to x", "testdb")]
    [InlineData("ALTER DATABASE MixedCase RENAME TO x", "mixedcase")]
    [InlineData("-- note\nALTER DATABASE \"a\"\"b\" SET TABLESPACE fast", "a\"b")]
    [InlineData("DROP DATABASE IF EXISTS \"TestDB\" WITH (FORCE);", "TestDB")]
    [InlineData("drop database shop", "shop")]
    [InlineData("CREATE DATABASE copy TEMPLATE \"Source\"", "Source")]
    [InlineData("CREATE DATABASE \"copy\" WITH OWNER = me TEMPLATE = src", "src")]
    public void Finds_Database_That_Needs_Exclusive_Access(string sql, string expected) =>
        Assert.Equal(expected, StatementClassifier.ExclusiveDatabase(sql));

    [Theory]
    [InlineData("ALTER DATABASE x OWNER TO me")]
    [InlineData("ALTER DATABASE x SET work_mem = '64MB'")]
    [InlineData("CREATE DATABASE x")]
    [InlineData("DROP TABLE x")]
    [InlineData("select 'ALTER DATABASE x RENAME TO y'")]
    public void Ignores_Other_Statements(string sql) => Assert.Null(StatementClassifier.ExclusiveDatabase(sql));

    private async Task<string> CreateDatabaseAsync(string name)
    {
        await using var c = await db.Server.OpenConnectionAsync("postgres");
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Ident.Quote(name)} WITH (FORCE); ", c);
        await cmd.ExecuteNonQueryAsync();
        await using var cmd2 = new NpgsqlCommand($"CREATE DATABASE {Ident.Quote(name)}", c);
        await cmd2.ExecuteNonQueryAsync();
        return name;
    }

    private async Task DropAsync(string name)
    {
        await using var c = await db.Server.OpenConnectionAsync("postgres");
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS {Ident.Quote(name)} WITH (FORCE)", c);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Query_Tab_Renames_Database_That_This_App_Is_Connected_To()
    {
        db.RequireServer();
        var name = await CreateDatabaseAsync("DbmRel_" + Guid.NewGuid().ToString("N")[..6]);
        var renamed = name + "_new";
        try
        {
            // the explorer browsed it (an idle pooled connection stays open for 2 minutes) ...
            await new CatalogService(db.Server, name).ListSchemasAsync(false);
            // ... and a table/query tab is open on it, idle
            await using var tab = new QuerySession(db.Server, name);
            await tab.ExecuteAsync("select 1", new CollectingSink());
            Assert.NotNull(tab.BackendPid);

            await using var editor = new QuerySession(db.Server, "postgres");
            var sink = new CollectingSink();
            var sum = await editor.ExecuteAsync($"ALTER DATABASE {Ident.Quote(name)} RENAME TO {Ident.Quote(renamed)};", sink);

            Assert.True(sum.Errors == 0, string.Join("\n", sink.Messages.Select(m => m.Text + " " + m.Detail)));
            Assert.Null(tab.BackendPid); // the idle tab let go; it reconnects on its next run
        }
        finally
        {
            await DropAsync(name);
            await DropAsync(renamed);
        }
    }

    [Fact]
    public async Task Busy_Session_Still_Blocks_And_Error_Names_It()
    {
        db.RequireServer();
        var name = await CreateDatabaseAsync("dbmrel_" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            await using var tab = new QuerySession(db.Server, name) { AutoCommit = false };
            await tab.ExecuteAsync("select 1", new CollectingSink()); // opens a transaction: must not be cut off
            Assert.Equal(TxState.InTransaction, tab.TxState);

            await using var editor = new QuerySession(db.Server, "postgres");
            var sink = new CollectingSink();
            await editor.ExecuteAsync($"ALTER DATABASE {name} RENAME TO {name}_x", sink);
            var err = sink.Messages.Single(m => m.Level == MessageLevel.Error);
            Assert.Equal("55006", err.SqlState);
            Assert.Contains($"pid {tab.BackendPid}", err.Detail);
            Assert.Contains("pg_terminate_backend", err.Detail);
            await tab.RollbackAsync();
        }
        finally { await DropAsync(name); }
    }

    [Fact]
    public async Task Form_Executor_Renames_And_Drops_Database_This_App_Is_Connected_To()
    {
        db.RequireServer();
        var name = await CreateDatabaseAsync("DbmForm_" + Guid.NewGuid().ToString("N")[..6]);
        var renamed = name + "_r";
        try
        {
            await new CatalogService(db.Server, name).ListSchemasAsync(false);
            var r = await DdlExecutor.ExecuteAsync(db.Server, "postgres", $"ALTER DATABASE {Ident.Quote(name)} RENAME TO {Ident.Quote(renamed)};");
            Assert.True(r.Success, r.Error);

            await new CatalogService(db.Server, renamed).ListSchemasAsync(false);
            var d = await DdlExecutor.ExecuteAsync(db.Server, "postgres", $"DROP DATABASE IF EXISTS {Ident.Quote(renamed)};");
            Assert.True(d.Success, d.Error);

            var again = await DdlExecutor.ExecuteAsync(db.Server, "postgres", $"DROP DATABASE IF EXISTS {Ident.Quote(renamed)};");
            Assert.True(again.Success);
            Assert.Contains(again.Notices, n => n.Contains("skipping"));
        }
        finally
        {
            await DropAsync(name);
            await DropAsync(renamed);
        }
    }
}
