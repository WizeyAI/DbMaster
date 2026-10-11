using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Connections;
using DbMaster.Core.Query;
using DbMaster.Core.Sql;
using DbMaster.Core.Transfer;
using Material.Icons;

namespace DbMaster.App.Forms;

/// <summary>Phase 3: import, export, copy, backup, restore and script files — all as background tasks.</summary>
public static class TransferActions
{
    public static void Register()
    {
        var tasksButton = new ToolbarItem { Icon = MaterialIconKind.ProgressClock, Tip = "Background tasks", Click = OpenTasks };
        Views.MainWindow.ToolbarExtensions.Add(tasksButton);
        TaskCenter.Changed += () => tasksButton.Badge = TaskCenter.ActiveCount > 0 ? TaskCenter.ActiveCount.ToString() : null;
        ExplorerActions.Extensions.Add(Build);
        ViewLocator.Register<TasksDocumentViewModel>(() => new TasksDocumentView());
        ViewLocator.Register<ImportDocumentViewModel>(() => new ImportDocumentView());
        CommandPaletteViewModel.CommandProviders.Add(main => new[]
        {
            new PaletteItem("Background tasks", "Imports, exports, backups and restores", MaterialIconKind.ProgressClock, () => { OpenTasks(main); return Task.CompletedTask; }) with { Menu = "Tools" },
            new PaletteItem("Import data…", "CSV, JSON, Excel into a table", MaterialIconKind.DatabaseImport, () => main.CurrentTarget() is { } t ? OpenImport(main, t, null, null) : Task.CompletedTask) with { Menu = "Tools" },
            new PaletteItem("Run SQL file…", "Stream a script of any size", MaterialIconKind.FileDocumentOutline, () => main.CurrentTarget() is { } t ? RunSqlFileAsync(main, t, null) : Task.CompletedTask) with { Menu = "Tools" },
        });
        MainViewModel.ScriptRunnerHandler = async (main, path) => { if (main.CurrentTarget() is { } t) await RunSqlFileAsync(main, t, path); else await Dialogs.InfoAsync("Run SQL file", "Connect to a database first."); };
    }

    public static void OpenTasks(MainViewModel main)
    {
        var existing = main.Documents.OfType<TasksDocumentViewModel>().FirstOrDefault();
        if (existing != null) main.ActiveDocument = existing; else main.Add(new TasksDocumentViewModel());
    }

    private static IEnumerable<MenuAction> Build(ExplorerNode node, MainViewModel main)
    {
        var t = node.Target;
        if (t == null) yield break;
        var o = node.Object;
        if (node.Type == NodeType.Database)
        {
            yield return MenuAction.Sub("Backup & restore", MaterialIconKind.Backup,
                new("Backup database (pg_dump)…", () => BackupAsync(main, t, null, null), MaterialIconKind.DatabaseExport),
                new("Restore (pg_restore)…", () => RestoreAsync(main, t), MaterialIconKind.BackupRestore),
                new("Run SQL file…", () => RunSqlFileAsync(main, t, null), MaterialIconKind.FileDocumentOutline));
            yield return new("Import data…", () => OpenImport(main, t, null, null), MaterialIconKind.DatabaseImport);
            yield break;
        }
        if (o == null) yield break;
        if (o.Kind == ObjectKind.Schema)
        {
            yield return MenuAction.Sub("Data", MaterialIconKind.SwapHorizontal,
                new("Export all tables…", async () =>
                {
                    var rels = (await new CatalogService(t.Server, t.Database).ListRelationsAsync(o.Name)).Where(r => r.IsTableLike).ToList();
                    await ExportAsync(main, t, rels);
                }, MaterialIconKind.Export),
                new("Import data…", () => OpenImport(main, t, o.Name, null), MaterialIconKind.DatabaseImport),
                new("Backup schema (pg_dump)…", () => BackupAsync(main, t, o.Name, null), MaterialIconKind.DatabaseExport));
            yield break;
        }
        if (o.IsRelation)
        {
            var items = new List<MenuAction>
            {
                new("Export…", () => ExportAsync(main, t, new List<DbObject> { o }), MaterialIconKind.Export),
            };
            if (o.IsTableLike)
            {
                items.Add(new("Import into this table…", () => OpenImport(main, t, o.Schema, o), MaterialIconKind.DatabaseImport));
                items.Add(new("Copy to another database…", () => CopyTableAsync(main, t, o), MaterialIconKind.ContentCopy));
                items.Add(new("Backup table (pg_dump)…", () => BackupAsync(main, t, null, o), MaterialIconKind.DatabaseExport));
            }
            yield return new MenuAction("Data", null, MaterialIconKind.SwapHorizontal) { Children = items };
        }
    }

    // ------------------------------------------------------------------ export

    private static readonly string[] Formats = { "CSV", "TSV", "Excel (.xlsx)", "JSON", "JSON Lines", "SQL INSERT", "Markdown", "HTML", "XML" };

    private static (TextFormat fmt, bool xlsx) ParseFormat(string s) => s switch
    {
        "TSV" => (TextFormat.Tsv, false), "Excel (.xlsx)" => (TextFormat.Csv, true), "JSON" => (TextFormat.Json, false), "JSON Lines" => (TextFormat.JsonLines, false),
        "SQL INSERT" => (TextFormat.SqlInsert, false), "Markdown" => (TextFormat.Markdown, false), "HTML" => (TextFormat.Html, false), "XML" => (TextFormat.Xml, false),
        _ => (TextFormat.Csv, false),
    };

    public static Task<bool> ExportAsync(MainViewModel main, DbTarget t, List<DbObject> tables, string? query = null, string? queryName = null)
    {
        bool single = tables.Count == 1 || query != null;
        var baseName = query != null ? queryName ?? "query" : tables.Count == 1 ? tables[0].Name : "export";
        var defaultDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return FormDialog.ShowAsync(new DdlForm
        {
            Title = query != null ? "Export query result" : tables.Count == 1 ? $"Export {tables[0].QualifiedName}" : $"Export {tables.Count} tables",
            Target = t, PreviewLabel = "What will be exported", PreviewEditable = false, ExecuteText = "Export",
            Fields =
            {
                new ChoiceField("format", "Format", Formats, "CSV"),
                new FileField("path", single ? "File" : "Folder", single ? Path.Combine(defaultDir, baseName + ".csv") : defaultDir) { Save = single, Folder = !single, SuggestedName = baseName + ".csv" },
                new TextField("where", "WHERE filter (optional)") { Mono = true, VisibleWhen = _ => query == null },
                new CheckField("header", "Header row", true),
                new ChoiceField("delim", "CSV delimiter", new[] { ",", ";", "|" }) { VisibleWhen = v => v.S("format") == "CSV" },
                new TextField("null", "NULL as", "") { VisibleWhen = v => v.S("format") is "CSV" or "TSV" or "Markdown" },
                new CheckField("bom", "UTF-8 BOM (helps Excel open CSV with accents)", false) { VisibleWhen = v => v.S("format") is "CSV" or "TSV" },
            },
            Validate = v => v.S("path").Length == 0 ? "Choose where to save." : null,
            BuildSql = v =>
            {
                var (fmt, xlsx) = ParseFormat(v.S("format"));
                var where = v.N("where") is { } w ? " WHERE " + w : "";
                if (query != null) return $"-- {v.S("format")} → {v.S("path")}\n{query}";
                return string.Join("\n", tables.Select(tb => $"-- {tb.QualifiedName} → {(single ? v.S("path") : Path.Combine(v.S("path"), $"{tb.Schema}.{tb.Name}.{Exporter.Extension(fmt, xlsx)}"))}\nSELECT * FROM {tb.QualifiedName}{where};"));
            },
            Execute = (v, _) =>
            {
                var (fmt, xlsx) = ParseFormat(v.S("format"));
                var opts = new ExportOptions { Format = fmt, Xlsx = xlsx, Header = v.B("header"), Delimiter = v.S("delim").FirstOrDefault(','), NullText = v["null"] as string ?? "", Utf8Bom = v.B("bom") };
                var path = v.S("path");
                var where = v.N("where") is { } w ? " WHERE " + w : "";
                var jobs = query != null
                    ? new List<(string name, string sql, string file)> { (queryName ?? "query", query, path) }
                    : tables.Select(tb => (name: tb.Name, sql: $"SELECT * FROM {tb.QualifiedName}{where}", file: single ? AdjustExt(path, fmt, xlsx) : Path.Combine(path, $"{tb.Schema}.{tb.Name}.{Exporter.Extension(fmt, xlsx)}"))).ToList();
                TaskCenter.Run(jobs.Count == 1 ? $"Export {jobs[0].name}" : $"Export {jobs.Count} tables", async (task, ct) =>
                {
                    long total = 0;
                    for (int i = 0; i < jobs.Count; i++)
                    {
                        var (name, sql, file) = jobs[i];
                        task.Write($"{name} → {file}");
                        var prog = new Progress<TransferProgress>(p => task.Report(jobs.Count > 1 ? (i + p.Fraction) / jobs.Count : -1, $"{name}: {p.Rows:N0} rows"));
                        var n = await Exporter.ExportAsync(t.Server, t.Database, sql, file, opts with { InsertTableName = name }, prog, ct);
                        total += n;
                        task.Write($"  {n:N0} rows");
                    }
                    var folder = Path.GetDirectoryName(jobs[0].file);
                    task.OpenResult = () => { OpenFolder(folder); return Task.CompletedTask; };
                    return $"{total:N0} rows exported";
                }, path);
                OpenTasks(main);
                return Task.FromResult<string?>(null);
            },
        });
    }

    private static string AdjustExt(string path, TextFormat fmt, bool xlsx)
    {
        var ext = "." + Exporter.Extension(fmt, xlsx);
        return Path.GetExtension(path).Equals(ext, StringComparison.OrdinalIgnoreCase) ? path : Path.ChangeExtension(path, ext);
    }

    public static void OpenFolder(string? folder)
    {
        if (folder == null || !Directory.Exists(folder)) return;
        try
        {
            if (OperatingSystem.IsWindows()) System.Diagnostics.Process.Start("explorer.exe", folder);
            else System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("xdg-open", folder) { UseShellExecute = false });
        }
        catch { /* best effort */ }
    }

    // ------------------------------------------------------------------ copy table

    public static Task<bool> CopyTableAsync(MainViewModel main, DbTarget t, DbObject table)
    {
        var profiles = AppServices.Connections.Profiles.Select(p => p.Name).ToList();
        return FormDialog.ShowAsync(new DdlForm
        {
            Title = "Copy table to another database", Subtitle = $"{t.Label} · {table.QualifiedName}", Target = t, PreviewLabel = "Plan", PreviewEditable = false, ExecuteText = "Copy",
            Fields =
            {
                new ChoiceField("conn", "Target connection", profiles, t.Profile.Name),
                new TextField("db", "Target database", t.Database),
                new TextField("schema", "Target schema", table.Schema),
                new TextField("name", "Target table", table.Name + (true ? "_copy" : "")),
                new CheckField("create", "Create the table (columns, keys, defaults, comments)", true),
                new CheckField("indexes", "Also create its indexes", true) { VisibleWhen = v => v.B("create") },
                new CheckField("truncate", "Truncate the target first", false) { VisibleWhen = v => !v.B("create") },
                new TextField("where", "Only rows WHERE (optional)") { Mono = true },
            },
            Validate = v => v.S("name").Length == 0 ? "Enter the target table name." : null,
            BuildSql = v => $"-- {(v.B("create") ? "CREATE TABLE" : "existing table")} {Ident.Qualified(v.S("schema"), v.S("name"))} on {v.S("conn")} / {v.S("db")}\n" +
                            $"COPY {table.QualifiedName} TO STDOUT  →  COPY {Ident.Qualified(v.S("schema"), v.S("name"))} FROM STDIN" + (v.N("where") is { } w ? $"\n-- WHERE {w}" : ""),
            Execute = async (v, _) =>
            {
                var profile = AppServices.Connections.Profiles.FirstOrDefault(p => p.Name == v.S("conn"));
                if (profile == null) return "Unknown connection.";
                var dst = await AppServices.Servers.OpenAsync(profile);
                if (dst == null) return "Could not connect to the target.";
                var o = new CopyTableOptions { TargetSchema = v.S("schema"), TargetTable = v.S("name"), CreateTable = v.B("create"), CopyIndexes = v.B("indexes"), Truncate = v.B("truncate"), Where = v.N("where") };
                var db = v.S("db");
                TaskCenter.Run($"Copy {table.Name} → {profile.Name}/{db}", async (task, ct) =>
                {
                    var prog = new Progress<TransferProgress>(p => task.Report(-1, p.Message ?? $"{p.Rows:N0} rows"));
                    var rows = await TableCopier.CopyAsync(t.Server, t.Database, table, dst, db, o, prog, ct);
                    AppServices.Caches.Invalidate(dst, db);
                    return $"{rows:N0} rows copied";
                });
                OpenTasks(main);
                return null;
            },
        });
    }

    // ------------------------------------------------------------------ backup / restore

    /// <summary>Finding a tool runs "--version" on every candidate, which can take seconds: never on the UI thread.</summary>
    private static Task<PgTool?> ToolAsync(string name, ServerSession s) => Task.Run(() => PgTools.Find(name, s.ServerVersion.Major, AppServices.Settings.PgToolsPath));

    private static async Task<bool> MissingToolAsync(string name, ServerSession s)
    {
        await Dialogs.ErrorAsync($"{name} not found",
            $"DbMaster needs {name} version {s.ServerVersion.Major} or newer. Install the PostgreSQL client tools, put them in a \"pgtools\" folder next to DbMaster.exe, or set the folder in Settings.",
            "Searched: " + string.Join("\n", PgTools.CandidateDirs(AppServices.Settings.PgToolsPath).Distinct().Take(12)));
        return false;
    }

    public static async Task<bool> BackupAsync(MainViewModel main, DbTarget t, string? schema, DbObject? table)
    {
        var tool = await ToolAsync("pg_dump", t.Server);
        if (tool == null) return await MissingToolAsync("pg_dump", t.Server);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm");
        var name = table != null ? $"{t.Database}-{table.Schema}.{table.Name}" : schema != null ? $"{t.Database}-{schema}" : t.Database;
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "DbMaster backups");
        DumpOptions Build(FormValues v) => new()
        {
            Format = v.S("format")[..1].ToLowerInvariant() switch { "p" => "p", "d" => "d", "t" => "t", _ => "c" },
            File = v.S("file"), Jobs = v.Int("jobs", 1), Compression = v.Long("compress") is long z ? (int)z : null,
            SchemaOnly = v.S("content") == "Schema only", DataOnly = v.S("content") == "Data only",
            Clean = v.B("clean"), IfExists = v.B("clean"), Create = v.B("create"), NoOwner = v.B("noowner"), NoPrivileges = v.B("noprivs"),
            Inserts = v.B("inserts"), ColumnInserts = v.B("inserts"),
            // pg_dump treats --schema as a psql-style pattern: unquoted names are folded to lower case
            Schemas = schema != null ? new() { Ident.Quote(schema) } : new(), Tables = table != null ? new() { table.QualifiedName } : new(),
            ExcludeTableData = v.S("excludedata").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
        };
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Backup with pg_dump", Subtitle = $"{name} · {tool.Path} ({tool.Version})", Target = t, Width = 700,
            PreviewLabel = "Command (the password is passed through the environment)", PreviewEditable = false, ExecuteText = "Start backup",
            Fields =
            {
                new ChoiceField("format", "Format", new[] { "Custom (compressed, for pg_restore)", "Plain SQL", "Directory (parallel)", "Tar" }),
                new FileField("file", "Output file or folder", Path.Combine(dir, $"{name}-{stamp}.dump")) { Save = true, FilterName = "Backup", Patterns = new[] { "*.dump", "*.sql", "*.tar", "*" } },
                new ChoiceField("content", "Content", new[] { "Schema and data", "Schema only", "Data only" }),
                new TextField("jobs", "Parallel jobs (directory format)", "4") { VisibleWhen = v => v.S("format").StartsWith("Directory") },
                new TextField("compress", "Compression level 0–9 (empty = default)", ""),
                new CheckField("clean", "Include DROP statements (--clean --if-exists)", false),
                new CheckField("create", "Include CREATE DATABASE", false) { VisibleWhen = _ => schema == null && table == null },
                new CheckField("noowner", "No owner (--no-owner)", false),
                new CheckField("noprivs", "No privileges (--no-privileges)", false),
                new CheckField("inserts", "INSERT statements instead of COPY (plain format, slower)", false) { VisibleWhen = v => v.S("format").StartsWith("Plain") },
                new TextField("excludedata", "Exclude data of tables (comma separated patterns)", "") { VisibleWhen = _ => table == null },
            },
            Validate = v => v.S("file").Length == 0 ? "Choose an output file." : null,
            BuildSql = v => PgToolRunner.Display(tool.Path, PgToolRunner.DumpArgs(t.Database, Build(v))),
            Execute = (v, _) =>
            {
                var o = Build(v);
                var folder = o.Format == "d" ? o.File : Path.GetDirectoryName(o.File);
                if (!string.IsNullOrEmpty(folder) && o.Format != "d") Directory.CreateDirectory(folder);
                TaskCenter.Run($"Backup {name}", async (task, ct) =>
                {
                    task.Write(PgToolRunner.Display(tool.Path, PgToolRunner.DumpArgs(t.Database, o)));
                    int objects = 0;
                    var code = await PgToolRunner.RunAsync(tool.Path, PgToolRunner.DumpArgs(t.Database, o), t.Server, line =>
                    {
                        task.Write(line);
                        if (line.Contains("dumping contents of table") || line.Contains("reading")) task.Report(-1, $"{++objects} steps · {Trim(line)}");
                    }, ct);
                    if (code != 0) throw new InvalidOperationException($"pg_dump exited with code {code}. See the log.");
                    long size = o.Format == "d" ? Directory.GetFiles(o.File).Sum(f => new FileInfo(f).Length) : new FileInfo(o.File).Length;
                    task.OpenResult = () => { OpenFolder(folder); return Task.CompletedTask; };
                    return $"Backup written ({TableDocumentViewModel.FormatBytes(size)})";
                }, o.File);
                OpenTasks(main);
                return Task.FromResult<string?>(null);
            },
        });
    }

    private static string Trim(string s) => s.Length > 90 ? s[..90] + "…" : s;

    public static async Task<bool> RestoreAsync(MainViewModel main, DbTarget t)
    {
        var tool = await ToolAsync("pg_restore", t.Server);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Restore", Subtitle = $"into {t.Label}", Target = t, Width = 700,
            PreviewLabel = "Command", PreviewEditable = false, ExecuteText = "Start restore", Danger = true,
            Fields =
            {
                new FileField("file", "Backup file (custom/tar/directory dump, or a plain .sql file)") { FilterName = "Backups", Patterns = new[] { "*.dump", "*.backup", "*.tar", "*.sql", "*" } },
                new CheckField("clean", "Drop existing objects first (--clean --if-exists)", false),
                new CheckField("noowner", "No owner (--no-owner)", true),
                new CheckField("noprivs", "No privileges (--no-privileges)", false),
                new ChoiceField("content", "Content", new[] { "Schema and data", "Schema only", "Data only" }),
                new CheckField("single", "Single transaction (all or nothing)", true),
                new TextField("jobs", "Parallel jobs (not with single transaction)", "1"),
                new InfoField("note", "Plain .sql files are run by DbMaster's streaming script runner; other formats use pg_restore."),
            },
            Validate = v => v.S("file").Length == 0 ? "Choose a backup file." : !File.Exists(v.S("file")) && !Directory.Exists(v.S("file")) ? "File not found." : null,
            BuildSql = v =>
            {
                var f = v.S("file");
                if (f.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)) return $"-- run {f} with the script runner{(v.B("single") ? " in one transaction" : "")}";
                if (tool == null) return "-- pg_restore not found";
                return PgToolRunner.Display(tool.Path, PgToolRunner.RestoreArgs(t.Database, Opts(v)));
            },
            Execute = async (v, _) =>
            {
                var f = v.S("file");
                if (f.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)) { StartScript(main, t, f, new ScriptRunOptions { SingleTransaction = v.B("single") }); return null; }
                if (tool == null) { await MissingToolAsync("pg_restore", t.Server); return "pg_restore not found."; }
                var o = Opts(v);
                TaskCenter.Run($"Restore into {t.Database}", async (task, ct) =>
                {
                    task.Write(PgToolRunner.Display(tool.Path, PgToolRunner.RestoreArgs(t.Database, o)));
                    int steps = 0;
                    var code = await PgToolRunner.RunAsync(tool.Path, PgToolRunner.RestoreArgs(t.Database, o), t.Server, line => { task.Write(line); task.Report(-1, $"{++steps} steps · {Trim(line)}"); }, ct);
                    AppServices.Caches.Invalidate(t.Server, t.Database);
                    if (code != 0) throw new InvalidOperationException($"pg_restore exited with code {code}. See the log.");
                    return "Restore complete";
                }, f);
                OpenTasks(main);
                return null;
            },
            AfterSuccess = async _ => await Task.CompletedTask,
        });

        RestoreOptions Opts(FormValues v) => new()
        {
            File = v.S("file"), Clean = v.B("clean"), IfExists = v.B("clean"), NoOwner = v.B("noowner"), NoPrivileges = v.B("noprivs"),
            SchemaOnly = v.S("content") == "Schema only", DataOnly = v.S("content") == "Data only", SingleTransaction = v.B("single"), Jobs = v.Int("jobs", 1),
        };
    }

    // ------------------------------------------------------------------ script files

    public static Task<bool> RunSqlFileAsync(MainViewModel main, DbTarget t, string? path) => FormDialog.ShowAsync(new DdlForm
    {
        Title = "Run SQL file", Subtitle = $"into {t.Label}", Target = t, PreviewLabel = "Summary", PreviewEditable = false, ExecuteText = "Run", Danger = t.Profile.IsProduction,
        Fields =
        {
            new FileField("file", "SQL file", path ?? "") { FilterName = "SQL", Patterns = new[] { "*.sql", "*.psql", "*.txt", "*" } },
            new CheckField("stop", "Stop at the first error", true),
            new CheckField("single", "Run everything in one transaction (roll back on error)", false),
            new InfoField("note", "The file is streamed statement by statement, so its size does not matter. psql meta-commands are skipped; COPY ... FROM stdin blocks from pg_dump are supported."),
        },
        Validate = v => !File.Exists(v.S("file")) ? "Choose an existing file." : null,
        BuildSql = v => File.Exists(v.S("file")) ? $"-- {v.S("file")} ({TableDocumentViewModel.FormatBytes(new FileInfo(v.S("file")).Length)})" : "",
        Execute = (v, _) =>
        {
            StartScript(main, t, v.S("file"), new ScriptRunOptions { StopOnError = v.B("stop"), SingleTransaction = v.B("single") });
            return Task.FromResult<string?>(null);
        },
    });

    private static void StartScript(MainViewModel main, DbTarget t, string file, ScriptRunOptions o)
    {
        TaskCenter.Run($"Run {Path.GetFileName(file)}", async (task, ct) =>
        {
            var prog = new Progress<ScriptProgress>(p => task.Report(p.Fraction, $"{p.Statements:N0} statements · {p.Errors} errors"));
            var r = await ScriptRunner.RunFileAsync(t.Server, t.Database, file, o, prog, task.Write, ct);
            AppServices.Caches.Invalidate(t.Server, t.Database);
            if (r.Cancelled) throw new OperationCanceledException();
            if (r.Errors > 0 && (o.StopOnError || o.SingleTransaction)) throw new InvalidOperationException(r.Messages.FirstOrDefault() ?? "Script failed");
            return $"{r.Statements:N0} statements, {r.Errors} errors in {QuerySession.Fmt(r.Elapsed)}";
        }, file);
        OpenTasks(main);
    }

    // ------------------------------------------------------------------ import

    public static async Task OpenImport(MainViewModel main, DbTarget t, string? schema, DbObject? table)
    {
        var doc = main.Add(new ImportDocumentViewModel(t, schema ?? table?.Schema ?? "public", table));
        await doc.InitAsync();
    }
}
