using DbMaster.Wpf.Services;
using DbMaster.Wpf.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using Npgsql;

namespace DbMaster.Wpf.Forms;

/// <summary>Properties forms: edit an existing object (or create a tablespace) with the generated SQL shown in the form.</summary>
public static partial class DdlActions
{
    private const string DefaultTablespace = "(database default)";

    /// <summary>Shown in the SQL box until a property is changed.</summary>
    private static string OrHint(string sql) => sql.Length > 0 ? sql : "-- Change a property above; the ALTER statements appear here.";

    /// <summary>Maintenance database used for statements about a whole database (it cannot be renamed while connected to).</summary>
    private static string MaintenanceDb(DbTarget t, string database) => t.Profile.Database != database ? t.Profile.Database : "postgres";

    /// <summary>The loaded explorer node for an object, or the closest loaded ancestor (for forms opened outside the tree).</summary>
    public static ExplorerNode? NodeFor(MainViewModel main, DbTarget t, DbObject o)
    {
        var all = main.Explorer.AllLoaded().Where(n => n.Profile.Id == t.Profile.Id).ToList();
        return all.FirstOrDefault(n => n.Object is { } x && x.Kind == o.Kind && x.Name == o.Name && x.Schema == o.Schema && x.ParentName == o.ParentName
                                       && (o.Kind is ObjectKind.Database or ObjectKind.Tablespace or ObjectKind.Role || n.Database == t.Database))
               ?? all.FirstOrDefault(n => n.Type == NodeType.Database && n.Database == t.Database)
               ?? all.FirstOrDefault(n => n.Type == NodeType.Connection);
    }

    /// <summary>"Edit" from an object's document. Returns the object as it is after the edit, or null if cancelled.</summary>
    public static async Task<DbObject?> EditFromDocumentAsync(MainViewModel main, DbTarget t, DbObject o)
    {
        var node = NodeFor(main, t, o);
        if (node == null) return null;
        switch (o.Kind)
        {
            case ObjectKind.Database:
                var newName = await EditDatabaseAsync(main, node, t, o.Name);
                return newName == null ? null : o with { Name = newName };
            case ObjectKind.Tablespace:
                var ts = await EditTablespaceAsync(main, node, t, o.Name);
                return ts == null ? null : o with { Name = ts };
            case ObjectKind.Role:
                return await RoleFormAsync(main, node, t, o) ? o : null;
            case ObjectKind.Column:
                return await AlterColumnAsync(main, node, t, o) ? o : null;
            default:
                return await PropertiesAsync(main, node, t, o);
        }
    }

    // ------------------------------------------------------------------ database

    /// <summary>Owner, tablespace, connection settings and comment of a database. Returns the (possibly new) name, or null if cancelled.</summary>
    public static async Task<string?> EditDatabaseAsync(MainViewModel main, ExplorerNode node, DbTarget t, string database)
    {
        var maintenance = MaintenanceDb(t, database);
        var old = await PropertiesSql.LoadDatabaseAsync(t.Server, maintenance, database);
        var roles = await RolesAsync(t);
        var spaces = await PropertiesSql.ListTablespaceNamesAsync(t.Server, maintenance);
        DatabaseProps Read(FormValues v) => new()
        {
            Name = v.S("name"), Owner = v.S("owner"), Tablespace = v.S("tablespace"), ConnectionLimit = v.Int("limit", -1),
            AllowConnections = v.B("allow"), IsTemplate = v.B("template"), Comment = v.N("comment"),
        };
        string? result = null;
        var ok = await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Database properties", Subtitle = database, Target = t, Database = maintenance,
            Fields =
            {
                new TextField("name", "Name", old.Name) { Required = true },
                new ChoiceField("owner", "Owner", roles, old.Owner) { Editable = true },
                new ChoiceField("tablespace", "Default tablespace", spaces, old.Tablespace)
                {
                    Help = "Moving physically copies every table and index that uses the default tablespace. No one may be connected to the database while it runs.",
                },
                new TextField("limit", "Connection limit (-1 = no limit)", old.ConnectionLimit.ToString()),
                new CheckField("allow", "Allow connections", old.AllowConnections),
                new CheckField("template", "Is template (can be cloned with CREATE DATABASE … TEMPLATE)", old.IsTemplate),
                new TextField("comment", "Comment", old.Comment ?? "") { Multiline = true },
                new CheckField("terminate", "Disconnect other sessions first, including this app's query tabs on this database", false)
                {
                    VisibleWhen = v => PropertiesSql.NeedsExclusiveAccess(old, Read(v)),
                    Help = "Renaming a database or moving its tablespace fails while anyone else is connected to it.",
                },
            },
            Validate = v =>
                v.S("name").Length == 0 ? "Enter a name." :
                !int.TryParse(v.S("limit"), out var l) || l < -1 ? "Connection limit must be -1 or a positive number." :
                PropertiesSql.AlterDatabase(old, Read(v)).Length == 0 ? "Nothing has changed yet." : null,
            BuildSql = v => OrHint(PropertiesSql.AlterDatabase(old, Read(v))),
            Execute = async (v, sql) =>
            {
                if (PropertiesSql.NeedsExclusiveAccess(old, Read(v)))
                {
                    t.Server.ClearPool(database);
                    if (v.B("terminate")) await TerminateSessionsAsync(t, maintenance, database);
                }
                var r = await DdlExecutor.ExecuteAsync(t.Server, maintenance, sql);
                return r.Success ? null : r.Error + (r.FailedStatement != null ? "\n\nIn: " + r.FailedStatement : "");
            },
            ExecuteText = "Save",
            AfterSuccess = async v =>
            {
                result = v.S("name");
                Dialogs.Notify("Database properties saved", NotifyLevel.Success);
                var root = node.Type == NodeType.Connection ? node : node.Ancestors().LastOrDefault() ?? node;
                await main.Explorer.RefreshAsync(root);
            },
        });
        return ok ? result : null;
    }

    /// <summary>
    /// ALTER DATABASE … RENAME TO, run from the maintenance database. This app's idle connections to the database are
    /// closed first (the executor does that); other clients can be disconnected with the check box.
    /// </summary>
    public static Task<bool> RenameDatabaseAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var maintenance = MaintenanceDb(t, o.Name);
        return FormDialog.ShowAsync(new DdlForm
        {
            Title = "Rename database", Subtitle = o.Name, Target = t, Database = maintenance,
            Fields =
            {
                new TextField("name", "New name", o.Name) { Required = true },
                new CheckField("terminate", "Disconnect other sessions first (other clients, and this app's tabs that are busy or in a transaction)", false)
                {
                    Help = "PostgreSQL refuses to rename a database while anyone else is connected to it. This app's idle tabs and pooled connections are closed automatically.",
                },
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : v.S("name") == o.Name ? "The name is unchanged." : null,
            BuildSql = v => DdlBuilder.Rename(o, v.S("name")),
            Execute = async (v, sql) =>
            {
                if (v.B("terminate")) await TerminateSessionsAsync(t, maintenance, o.Name);
                var r = await Task.Run(() => DdlExecutor.ExecuteAsync(t.Server, maintenance, sql));
                if (!r.Success) return r.Error + (r.FailedStatement != null ? "\n\nIn: " + r.FailedStatement : "");
                if (r.StatementsRun == 0) return "Nothing was executed: the SQL box is empty.";
                // confirm it really happened before reporting success
                var stillThere = await new CatalogService(t.Server, maintenance).WithConnAsync(c =>
                    Db.ScalarAsync<bool>(c, "select exists(select 1 from pg_database where datname = $1)", default, o.Name), default);
                return stillThere == true ? $"The statement ran, but database \"{o.Name}\" still has its old name. Check the SQL box: it may have been edited." : null;
            },
            ExecuteText = "Rename",
            AfterSuccess = async v =>
            {
                Dialogs.Notify($"Database renamed to {v.S("name")}", NotifyLevel.Success);
                var root = node.Type == NodeType.Connection ? node : node.Ancestors().LastOrDefault() ?? node;
                await main.Explorer.RefreshAsync(root);
            },
        });
    }

    private static async Task TerminateSessionsAsync(DbTarget t, string maintenance, string database)
    {
        await using var c = await t.Server.OpenConnectionAsync(maintenance);
        await using var cmd = new NpgsqlCommand("select count(pg_terminate_backend(pid)) from pg_stat_activity where datname = $1 and pid <> pg_backend_pid()", c);
        cmd.Parameters.Add(new NpgsqlParameter { Value = database });
        await cmd.ExecuteScalarAsync();
        await Task.Delay(300); // let the backends exit before RENAME / SET TABLESPACE checks for them
    }

    // ------------------------------------------------------------------ tablespace

    private static IEnumerable<FormField> TablespaceOptionFields(TablespaceProps? old) => new FormField[]
    {
        new TextField("opt_seq_page_cost", "seq_page_cost (optional)", old?.Options.GetValueOrDefault("seq_page_cost") ?? "") { Placeholder = "server setting (1.0)" },
        new TextField("opt_random_page_cost", "random_page_cost (optional)", old?.Options.GetValueOrDefault("random_page_cost") ?? "") { Placeholder = "server setting (4.0; ~1.1 for SSD)" },
        new TextField("opt_effective_io_concurrency", "effective_io_concurrency (optional)", old?.Options.GetValueOrDefault("effective_io_concurrency") ?? "") { Placeholder = "server setting" },
        new TextField("opt_maintenance_io_concurrency", "maintenance_io_concurrency (optional)", old?.Options.GetValueOrDefault("maintenance_io_concurrency") ?? "") { Placeholder = "server setting" },
    };

    private static Dictionary<string, string> ReadOptions(FormValues v) =>
        TablespaceProps.OptionNames.Where(k => v.S("opt_" + k).Length > 0).ToDictionary(k => k, k => v.S("opt_" + k));

    private static string? OptionsProblem(FormValues v) =>
        TablespaceProps.OptionNames.FirstOrDefault(k => v.S("opt_" + k).Length > 0 && !PropertiesSql.IsValidOption(v.S("opt_" + k))) is { } bad
            ? $"{bad} must be a number." : null;

    public static async Task<bool> CreateTablespaceAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var roles = await RolesAsync(t);
        TablespaceProps Read(FormValues v) => new() { Name = v.S("name"), Owner = v.S("owner"), Location = v.S("location"), Options = ReadOptions(v), Comment = v.N("comment") };
        var fields = new List<FormField>
        {
            new TextField("name", "Name") { Required = true },
            new ChoiceField("owner", "Owner", roles, t.Server.CurrentUser) { Editable = true },
            new TextField("location", "Location (directory on the database server)") { Required = true, Placeholder = @"D:\pgdata\fast_ssd  or  /mnt/ssd/pg",
                Help = "Must already exist, be empty and be owned by the account the PostgreSQL service runs as. Needs superuser." },
        };
        fields.AddRange(TablespaceOptionFields(null));
        fields.Add(new TextField("comment", "Comment"));
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create tablespace", Target = t,
            Fields = fields,
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : v.S("location").Length == 0 ? "Enter the directory on the server." : OptionsProblem(v),
            BuildSql = v => PropertiesSql.CreateTablespace(Read(v)),
            ExecuteText = "Create",
            AfterSuccess = async _ => await RefreshTablespacesAsync(main, node),
        });
    }

    /// <summary>Returns the (possibly new) name, or null if cancelled.</summary>
    public static async Task<string?> EditTablespaceAsync(MainViewModel main, ExplorerNode node, DbTarget t, string name)
    {
        var old = await PropertiesSql.LoadTablespaceAsync(t.Server, t.Database, name);
        var roles = await RolesAsync(t);
        TablespaceProps Read(FormValues v) => old with { Name = v.S("name"), Owner = v.S("owner"), Options = ReadOptions(v), Comment = v.N("comment") };
        var fields = new List<FormField>
        {
            new InfoField("location", "Location: " + (old.Location.Length > 0 ? old.Location : "(inside the data directory)")),
            new TextField("name", "Name", old.Name) { Required = true },
            new ChoiceField("owner", "Owner", roles, old.Owner) { Editable = true },
        };
        fields.AddRange(TablespaceOptionFields(old));
        fields.Add(new TextField("comment", "Comment", old.Comment ?? ""));
        string? result = null;
        var ok = await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Tablespace properties", Subtitle = name, Target = t,
            Fields = fields,
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : OptionsProblem(v) ?? (PropertiesSql.AlterTablespace(old, Read(v)).Length == 0 ? "Nothing has changed yet." : null),
            BuildSql = v => OrHint(PropertiesSql.AlterTablespace(old, Read(v))),
            ExecuteText = "Save",
            AfterSuccess = async v => { result = v.S("name"); await RefreshTablespacesAsync(main, node); },
        });
        return ok ? result : null;
    }

    private static async Task RefreshTablespacesAsync(MainViewModel main, ExplorerNode node)
    {
        var root = node.Type == NodeType.Connection ? node : node.Ancestors().LastOrDefault() ?? node;
        var folder = root.Children?.FirstOrDefault(c => c.FolderKind == "tablespaces");
        await main.Explorer.RefreshAsync(folder ?? root);
    }

    // ------------------------------------------------------------------ any object

    /// <summary>Name, schema, owner, tablespace and comment of any object. Returns the object after the edit, or null if cancelled.</summary>
    public static async Task<DbObject?> PropertiesAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var old = await PropertiesSql.LoadObjectAsync(cat, o);
        var fields = new List<FormField> { new TextField("name", "Name", old.Name) { Required = true } };
        if (PropertiesSql.HasSchema(o))
            fields.Add(new ChoiceField("schema", "Schema", await SchemasAsync(t), old.Schema));
        if (PropertiesSql.HasOwner(o.Kind))
            fields.Add(new ChoiceField("owner", "Owner", await RolesAsync(t), old.Owner) { Editable = true });
        string dbDefault = "pg_default";
        if (PropertiesSql.HasTablespace(o.Kind))
        {
            dbDefault = await PropertiesSql.DatabaseDefaultTablespaceAsync(cat);
            var spaces = (await PropertiesSql.ListTablespaceNamesAsync(t.Server, t.Database)).Prepend(DefaultTablespace).ToList();
            fields.Add(new ChoiceField("tablespace", "Tablespace", spaces, string.IsNullOrEmpty(old.Tablespace) ? DefaultTablespace : old.Tablespace)
            {
                Help = o.Kind == ObjectKind.PartitionedTable
                    ? "For a partitioned table this sets where new partitions go; existing partitions stay where they are."
                    : "Moving rewrites the data and locks it (ACCESS EXCLUSIVE) while it runs.",
            });
        }
        fields.Add(new TextField("comment", "Comment", old.Comment ?? "") { Multiline = true });

        ObjectProps Read(FormValues v) => new()
        {
            Name = v.S("name"), Schema = v.N("schema") ?? old.Schema, Owner = v.N("owner") ?? old.Owner, Comment = v.N("comment"),
            Tablespace = v.S("tablespace") is var ts && ts == DefaultTablespace ? "" : v.N("tablespace") ?? old.Tablespace,
        };
        DbObject? result = null;
        var ok = await FormDialog.ShowAsync(new DdlForm
        {
            Title = $"{DbObject.KindSql(o.Kind)[..1]}{DbObject.KindSql(o.Kind)[1..].ToLowerInvariant()} properties", Subtitle = o.DisplayName, Target = t,
            Fields = fields,
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : PropertiesSql.AlterObject(o, old, Read(v), dbDefault).Length == 0 ? "Nothing has changed yet." : null,
            BuildSql = v => OrHint(PropertiesSql.AlterObject(o, old, Read(v), dbDefault)),
            ExecuteText = "Save",
            AfterSuccess = async v =>
            {
                var now = Read(v);
                result = o with { Name = now.Name, Schema = now.Schema ?? o.Schema, Owner = now.Owner, Comment = now.Comment };
                await RefreshOwnerAsync(main, node.Parent ?? node);
            },
        });
        return ok ? result : null;
    }
}
