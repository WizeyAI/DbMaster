using DbMaster.Wpf.Forms;
using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using DbMaster.Core.Admin;
using DbMaster.Core.Ddl;

namespace DbMaster.Wpf.Admin;

/// <summary>VACUUM / ANALYZE / REINDEX / CLUSTER on tables, indexes, a schema or the whole database, run as a background task.</summary>
public static class MaintenanceForm
{
    public static Task<bool> ShowAsync(MainViewModel main, DbTarget t, List<string> targets, string op, string? reindexKind)
    {
        // targets: qualified tables; empty = whole database
        var scope = targets.Count == 0 ? $"database {t.Database}" : targets.Count == 1 ? targets[0] : $"{targets.Count} tables";
        return FormDialog.ShowAsync(new DdlForm
        {
            Title = "Maintenance", Subtitle = scope, Target = t, ExecuteText = "Run", PreviewLabel = "Statements", PreviewEditable = true,
            Fields =
            {
                new ChoiceField("op", "Operation", new[] { "VACUUM", "ANALYZE", "REINDEX", "CLUSTER" }, op),
                new CheckField("full", "FULL (rewrites the table, takes an exclusive lock)", false) { VisibleWhen = v => v.S("op") == "VACUUM" },
                new CheckField("freeze", "FREEZE", false) { VisibleWhen = v => v.S("op") == "VACUUM" },
                new CheckField("analyze", "ANALYZE as well", true) { VisibleWhen = v => v.S("op") == "VACUUM" },
                new CheckField("skiplocked", "SKIP_LOCKED", false) { VisibleWhen = v => v.S("op") is "VACUUM" or "ANALYZE" },
                new CheckField("concurrently", "CONCURRENTLY (no write lock)", true) { VisibleWhen = v => v.S("op") == "REINDEX" },
                new CheckField("verbose", "VERBOSE", true),
                new InfoField("note", "VACUUM and REINDEX CONCURRENTLY run outside a transaction, one statement at a time, in the background. Progress appears under Monitor → Running maintenance."),
            },
            BuildSql = v =>
            {
                var o = new MaintenanceOptions { Operation = v.S("op"), Full = v.B("full"), Freeze = v.B("freeze"), Analyze = v.B("analyze"), SkipLocked = v.B("skiplocked"), Concurrently = v.B("concurrently"), Verbose = v.B("verbose") };
                if (targets.Count == 0)
                    return AdminService.MaintenanceSql(o, o.Operation == "REINDEX" ? "DATABASE " + DbMaster.Core.Sql.Ident.Quote(t.Database) : null, t.Server.ServerVersionNum);
                return string.Join("\n", targets.Select(tb => AdminService.MaintenanceSql(o, o.Operation == "REINDEX" ? (reindexKind ?? "TABLE") + " " + tb : tb, t.Server.ServerVersionNum)));
            },
            Execute = (_, sql) =>
            {
                var statements = DbMaster.Core.Sql.SqlSplitter.Split(sql).Select(s => s.Text).ToList();
                TaskCenter.Run($"Maintenance: {scope}", async (task, ct) =>
                {
                    await using var conn = await t.Server.OpenConnectionAsync(t.Database, ct);
                    conn.Notice += (_, e) => task.Write($"{e.Notice.Severity}: {e.Notice.MessageText}");
                    for (int i = 0; i < statements.Count; i++)
                    {
                        task.Report((double)i / statements.Count, statements[i]);
                        task.Write(statements[i]);
                        await using var cmd = new Npgsql.NpgsqlCommand(statements[i], conn) { CommandTimeout = 0 };
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    return $"{statements.Count} statement(s) done";
                });
                TransferActions.OpenTasks(main);
                return Task.FromResult<string?>(null);
            },
        });
    }
}
