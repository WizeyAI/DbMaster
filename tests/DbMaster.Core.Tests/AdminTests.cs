using DbMaster.Core.Admin;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Query;
using Npgsql;

namespace DbMaster.Core.Tests;

public class AdminTests(TestDb db) : IClassFixture<TestDb>
{
    private AdminService Admin => new(db.Server, db.Database);

    private async Task<List<string?[]>> Rows(string sql)
    {
        await using var q = new QuerySession(db.Server, db.Database);
        var sink = new CollectingSink();
        var s = await q.ExecuteAsync(sql, sink);
        Assert.True(s.Errors == 0, string.Join("\n", sink.Messages.Select(m => m.Text)));
        return sink.Results.Count > 0 ? sink.Results[0].Rows : new();
    }

    [Fact]
    public async Task Samples_Server()
    {
        db.RequireServer();
        var a = await Admin.SampleAsync();
        await db.ExecAsync("select 1");
        var b = await Admin.SampleAsync();
        // Cluster-wide counters: a database dropped by a parallel test class can lower the sum, so only check they are live.
        Assert.True(b.XactCommit > 0);
        Assert.True(a.MaxConnections > 0);
        Assert.True(a.TotalSizeBytes > 0);
        Assert.NotEmpty(await Admin.DatabasesAsync());
    }

    [Fact]
    public async Task Sees_Blocking_And_Cancels()
    {
        db.RequireServer();
        await db.ExecAsync("create table lockme (id int primary key); insert into lockme values (1)");
        await using var holder = await db.Server.OpenConnectionAsync(db.Database);
        await using var tx = await holder.BeginTransactionAsync();
        await new NpgsqlCommand("update lockme set id = id where id = 1", holder, tx).ExecuteNonQueryAsync();
        await using var waiter = await db.Server.OpenConnectionAsync(db.Database);
        var waitTask = new NpgsqlCommand("update lockme set id = id where id = 1", waiter).ExecuteNonQueryAsync();
        ActivityRow? blocked = null;
        for (int i = 0; i < 50 && blocked == null; i++)
        {
            await Task.Delay(100);
            blocked = (await Admin.ActivityAsync(true, false)).FirstOrDefault(r => r.Pid == waiter.ProcessID && r.BlockedBy.Length > 0);
        }
        Assert.NotNull(blocked);
        Assert.Contains(holder.ProcessID, blocked!.BlockedBy);
        var locks = await Admin.LocksAsync();
        Assert.Contains(locks, l => l.Pid == waiter.ProcessID && !l.Granted);
        Assert.True((await Admin.SampleAsync()).BlockedSessions >= 1);
        Assert.True(await Admin.CancelBackendAsync(waiter.ProcessID));
        var ex = await Assert.ThrowsAsync<PostgresException>(() => waitTask);
        Assert.Equal("57014", ex.SqlState);
        await tx.RollbackAsync();
        await using var victim = new NpgsqlConnection(db.Server.BuildConnectionString(db.Database, pooling: false));
        await victim.OpenAsync();
        Assert.True(await Admin.TerminateBackendAsync(victim.ProcessID));
    }

    [Fact]
    public async Task Reads_Settings_Health_And_Privileges()
    {
        db.RequireServer();
        var settings = await Admin.SettingsAsync();
        Assert.Contains(settings, s => s.Name == "work_mem" && s.Unit == "kB");
        Assert.Contains(settings, s => s.EnumValues != null);
        await db.ExecAsync("create table health1 (id int primary key, v text); create index health1_v on health1(v); create index health1_v2 on health1(v); insert into health1 select g, g::text from generate_series(1,100) g; delete from health1 where id < 50; analyze health1");
        var tables = await Rows(AdminService.TableHealthSql);
        Assert.Contains(tables, r => r[1] == "health1");
        var idx = await Rows(AdminService.IndexHealthSql);
        Assert.Contains(idx, r => r[2] == "health1_v2" && r[6] == "duplicate");
        Assert.NotEmpty(await Rows(AdminService.ServerInfoSql));
        Assert.NotEmpty(await Rows(AdminService.RolesOverviewSql));
        await Rows(AdminService.ReplicationSql);
        await Rows(AdminService.SlotsSql);
        var matrix = await Rows(Admin.PrivilegeMatrixSql(db.Profile.Username, "public"));
        Assert.Contains(matrix, r => r[0] == "health1" && r[2] == "✓");
        Assert.Equal("ALTER SYSTEM SET work_mem = '64MB';", AdminService.AlterSystemSql("work_mem", "64MB"));
        await Admin.ProgressAsync();
    }

    [Fact]
    public async Task Runs_Maintenance()
    {
        db.RequireServer();
        await db.ExecAsync("create table maint1 (id int primary key); insert into maint1 select generate_series(1, 1000)");
        foreach (var (op, target) in new[] { ("VACUUM", "maint1"), ("ANALYZE", "maint1"), ("REINDEX", "TABLE maint1"), ("CLUSTER", "maint1 USING maint1_pkey") })
        {
            var sql = AdminService.MaintenanceSql(new MaintenanceOptions { Operation = op, Analyze = true, Verbose = false }, target);
            var r = await DdlExecutor.ExecuteAsync(db.Server, db.Database, sql);
            Assert.True(r.Success, sql + " => " + r.Error);
        }
        Assert.Equal("VACUUM (FULL, FREEZE, ANALYZE, VERBOSE);", AdminService.MaintenanceSql(new MaintenanceOptions { Full = true, Freeze = true }, null));
        Assert.Equal("REINDEX (VERBOSE, CONCURRENTLY) INDEX x;", AdminService.MaintenanceSql(new MaintenanceOptions { Operation = "REINDEX", Concurrently = true }, "INDEX x"));
    }

    [Fact]
    public async Task Statements_Query_Matches_Version()
    {
        db.RequireServer();
        var sql = Admin.StatementsSql("total", 50);
        Assert.Contains(db.Server.ServerVersionNum >= 130000 ? "total_exec_time" : "total_time", sql);
        if (await Admin.HasPgStatStatementsAsync()) Assert.NotNull(await Rows(sql));
    }
}
