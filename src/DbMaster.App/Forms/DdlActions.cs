using DbMaster.App.Services;
using DbMaster.App.ViewModels;
using DbMaster.Core.Catalog;
using DbMaster.Core.Ddl;
using DbMaster.Core.Sql;
using Material.Icons;

namespace DbMaster.App.Forms;

/// <summary>Phase 2: create / alter / drop for every object type, all through previewed SQL.</summary>
public static partial class DdlActions
{
    public static void Register()
    {
        ExplorerActions.Extensions.Add(Build);
        ObjectDocumentViewModel.EditHandler = EditFromDocumentAsync;
        TableDocumentViewModel.DesignHandler = (main, t, o) => TableDesignerViewModel.OpenAsync(main, t, o.Schema, o);
    }

    private static readonly string[] CommonTypes =
    {
        "bigint", "integer", "smallint", "numeric", "numeric(12,2)", "real", "double precision", "text", "varchar(255)", "char(1)", "boolean",
        "uuid", "date", "time", "timestamp", "timestamptz", "interval", "jsonb", "json", "bytea", "inet", "cidr", "text[]", "integer[]", "tsvector", "money", "xml",
    };

    // ------------------------------------------------------------------ catalog helpers

    private static async Task<List<string>> RolesAsync(DbTarget t) =>
        (await new CatalogService(t.Server, t.Database).ListRolesAsync()).Select(r => r.Name).Where(n => !n.StartsWith("pg_")).ToList();

    private static async Task<List<string>> SchemasAsync(DbTarget t) =>
        (await new CatalogService(t.Server, t.Database).ListSchemasAsync(false)).Select(s => s.Name).ToList();

    private static async Task<List<string>> TypesAsync(DbTarget t)
    {
        var cache = await AppServices.Caches.GetAsync(t.Server, t.Database);
        return CommonTypes.Concat(cache.Types).Distinct().ToList();
    }

    private static async Task<List<string>> ColumnsAsync(DbTarget t, uint oid) =>
        (await new CatalogService(t.Server, t.Database).ListColumnsAsync(oid)).Select(c => c.Name).ToList();

    private static async Task<List<string>> TablesAsync(DbTarget t)
    {
        var cache = await AppServices.Caches.GetAsync(t.Server, t.Database);
        return cache.Relations.Where(r => r.Kind is 'r' or 'p' && r.Schema is not ("pg_catalog" or "information_schema")).Select(r => Ident.Qualified(r.Schema, r.Name)).OrderBy(x => x).ToList();
    }

    private static async Task<List<string>> TriggerFunctionsAsync(DbTarget t) =>
        await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.QueryAsync(c,
            "select p.oid::regproc::text from pg_proc p join pg_namespace n on n.oid = p.pronamespace where p.prorettype = 'trigger'::regtype and n.nspname not in ('pg_catalog','information_schema') order by 1",
            r => r.S(0), default));

    /// <summary>Re-runs the nearest loader that actually queries the catalog (schema, relation, database or server).</summary>
    public static async Task RefreshOwnerAsync(MainViewModel main, ExplorerNode node)
    {
        var n = node;
        while (n != null && !(n.Type is NodeType.Connection or NodeType.Database ||
                               (n.Type == NodeType.Object && n.Object is { } o && (o.Kind == ObjectKind.Schema || o.IsRelation)) ||
                               (n.Type == NodeType.Folder && n.FolderKind is "roles" or "tablespaces" or "eventtriggers" or "publications" or "subscriptions" or "fservers" or "fdws" or "languages" or "casts" or "extensions")))
            n = n.Parent;
        if (n == null) return;
        if (n.Server != null && n.Database != null) AppServices.Caches.Invalidate(n.Server, n.Database);
        await main.Explorer.ExpandAsync(n, reload: true);
    }

    private static Func<FormValues, Task> Refresh(MainViewModel main, ExplorerNode node, bool parent = false) =>
        async _ => await RefreshOwnerAsync(main, parent && node.Parent != null ? node.Parent : node);

    private static string SchemaOf(ExplorerNode n) => n.SchemaName ?? n.Object?.Schema ?? "public";

    // ------------------------------------------------------------------ menu

    public static IEnumerable<MenuAction> Build(ExplorerNode node, MainViewModel main)
    {
        var t = node.Target;
        if (t == null) yield break;
        var o = node.Object;

        switch (node.Type)
        {
            case NodeType.Connection:
                yield return new("Create database…", () => CreateDatabaseAsync(main, node, t), MaterialIconKind.DatabasePlus);
                yield return new("Create role…", () => RoleFormAsync(main, node, t, null), MaterialIconKind.AccountPlus);
                yield return new("Create tablespace…", () => CreateTablespaceAsync(main, node, t), MaterialIconKind.Harddisk);
                yield break;
            case NodeType.Database:
                yield return new("Properties…", () => EditDatabaseAsync(main, node, t, o!.Name), MaterialIconKind.Pencil);
                yield return MenuAction.Separator;
                yield return new("Create schema…", () => CreateSchemaAsync(main, node, t), MaterialIconKind.FolderPlus);
                yield return new("Create extension…", () => CreateExtensionAsync(main, node, t), MaterialIconKind.PuzzlePlus);
                yield return MenuAction.Separator;
                yield return new("Rename database…", () => RenameAsync(main, node, t with { Database = t.Profile.Database == o!.Name ? "postgres" : t.Profile.Database }, o!), MaterialIconKind.RenameBox);
                yield return new("Grant / revoke…", () => GrantAsync(main, node, t, o!), MaterialIconKind.ShieldAccount);
                yield return new("Drop database…", () => DropAsync(main, node, t with { Database = o!.Name == t.Profile.Database ? "postgres" : t.Profile.Database }, o!), MaterialIconKind.DatabaseRemove, Danger: true);
                yield break;
            case NodeType.Folder:
                foreach (var a in FolderActions(node, main, t)) yield return a;
                yield break;
        }
        if (o == null) yield break;

        switch (o.Kind)
        {
            case ObjectKind.Schema:
                yield return MenuAction.Sub("Create", MaterialIconKind.Plus,
                    new("Table…", () => TableDesignerViewModel.OpenAsync(main, t, o.Name, null), MaterialIconKind.TablePlus),
                    new("View…", () => CreateViewAsync(main, node, t, o.Name, false), MaterialIconKind.TableEye),
                    new("Materialized view…", () => CreateViewAsync(main, node, t, o.Name, true), MaterialIconKind.TableRefresh),
                    new("Function…", () => NewRoutine(main, t, o.Name, false), MaterialIconKind.FunctionVariant),
                    new("Procedure…", () => NewRoutine(main, t, o.Name, true), MaterialIconKind.CodeBraces),
                    new("Sequence…", () => SequenceFormAsync(main, node, t, o.Name, null), MaterialIconKind.FormatListNumbered),
                    new("Enum type…", () => CreateEnumAsync(main, node, t, o.Name), MaterialIconKind.FormatListBulleted),
                    new("Domain…", () => CreateDomainAsync(main, node, t, o.Name), MaterialIconKind.CheckCircle));
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: false)) yield return a;
                yield break;

            case ObjectKind.Table or ObjectKind.PartitionedTable or ObjectKind.ForeignTable:
                yield return new("Edit structure…", () => TableDesignerViewModel.OpenAsync(main, t, o.Schema, o), MaterialIconKind.TableEdit);
                yield return new("Add column…", () => AddColumnAsync(main, node, t, o), MaterialIconKind.TableColumnPlusAfter);
                yield return new("Create index…", () => CreateIndexAsync(main, node, t, o), MaterialIconKind.SortAscending);
                yield return MenuAction.Sub("Add constraint", MaterialIconKind.KeyLink,
                    new("Primary key…", () => AddKeyAsync(main, node, t, o, primary: true), MaterialIconKind.Key),
                    new("Unique…", () => AddKeyAsync(main, node, t, o, primary: false), MaterialIconKind.KeyVariant),
                    new("Foreign key…", () => AddForeignKeyAsync(main, node, t, o), MaterialIconKind.KeyLink),
                    new("Check…", () => AddCheckAsync(main, node, t, o), MaterialIconKind.CheckCircle));
                yield return new("Create trigger…", () => CreateTriggerAsync(main, node, t, o), MaterialIconKind.LightningBolt);
                yield return MenuAction.Sub("Row level security", MaterialIconKind.ShieldLock,
                    new("Create policy…", () => CreatePolicyAsync(main, node, t, o), MaterialIconKind.ShieldPlus),
                    new("Enable RLS", () => RunAsync(main, node, t, "Enable row level security", DdlBuilder.SetRowLevelSecurity(o.QualifiedName, true, false))),
                    new("Enable and force RLS", () => RunAsync(main, node, t, "Force row level security", DdlBuilder.SetRowLevelSecurity(o.QualifiedName, true, true))),
                    new("Disable RLS", () => RunAsync(main, node, t, "Disable row level security", DdlBuilder.SetRowLevelSecurity(o.QualifiedName, false, false))));
                yield return MenuAction.Separator;
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: true)) yield return a;
                yield return new("Truncate…", () => TruncateAsync(main, node, t, o), MaterialIconKind.Eraser, Danger: true);
                yield break;

            case ObjectKind.View:
                yield return new("Edit definition", () => main.OpenObjectAsync(t, o), MaterialIconKind.Pencil);
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.MaterializedView:
                yield return new("Refresh", () => RunAsync(main, node, t, "Refresh materialized view", DdlBuilder.RefreshMaterializedView(o, false)), MaterialIconKind.Refresh);
                yield return new("Refresh concurrently", () => RunAsync(main, node, t, "Refresh materialized view", DdlBuilder.RefreshMaterializedView(o, true)), MaterialIconKind.Refresh);
                yield return new("Create index…", () => CreateIndexAsync(main, node, t, o), MaterialIconKind.SortAscending);
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.Function or ObjectKind.Procedure or ObjectKind.TriggerFunction or ObjectKind.WindowFunction or ObjectKind.Aggregate:
                if (o.Kind != ObjectKind.Aggregate) yield return new("Edit definition", () => main.OpenObjectAsync(t, o), MaterialIconKind.Pencil);
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.Sequence:
                yield return new("Alter sequence…", () => SequenceFormAsync(main, node, t, o.Schema, o), MaterialIconKind.Pencil);
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: true, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.Enum:
                yield return new("Add value…", () => AddEnumValueAsync(main, node, t, o), MaterialIconKind.Plus);
                foreach (var a in Common(node, main, t, o, rename: true, owner: true, comment: true, grant: false, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.Domain or ObjectKind.Composite or ObjectKind.Range or ObjectKind.Type or ObjectKind.Collation:
                foreach (var a in Common(node, main, t, o, rename: true, owner: o.Kind != ObjectKind.Collation, comment: true, grant: false, setSchema: true)) yield return a;
                yield break;

            case ObjectKind.Column:
                yield return new("Rename column…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Alter column…", () => AlterColumnAsync(main, node, t, o), MaterialIconKind.Pencil);
                yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
                yield return new("Drop column…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Index:
                yield return new("Properties…", () => PropertiesAsync(main, node, t, o), MaterialIconKind.Pencil);
                yield return new("Rename index…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
                yield return new("Drop index…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Constraint:
                yield return new("Rename constraint…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Validate", () => RunAsync(main, node, t, "Validate constraint", DdlBuilder.ValidateConstraint(Ident.Qualified(o.Schema, o.ParentName!), o.Name)), MaterialIconKind.CheckCircle);
                yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
                yield return new("Drop constraint…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Trigger:
                yield return new("Enable", () => RunAsync(main, node, t, "Enable trigger", DdlBuilder.SetTriggerEnabled(o, true)), MaterialIconKind.Play);
                yield return new("Disable", () => RunAsync(main, node, t, "Disable trigger", DdlBuilder.SetTriggerEnabled(o, false)), MaterialIconKind.Pause);
                yield return new("Rename trigger…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Drop trigger…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Policy or ObjectKind.Rule:
                yield return new("Rename…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Drop…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Role:
                yield return new("Edit role…", () => RoleFormAsync(main, node, t, o), MaterialIconKind.AccountEdit);
                yield return new("Rename role…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
                yield return new("Drop role…", () => DropAsync(main, node, t, o), MaterialIconKind.AccountRemove, Danger: true);
                yield break;

            case ObjectKind.Extension:
                yield return new("Update to latest version", () => RunAsync(main, node, t, "Update extension", $"ALTER EXTENSION {Ident.Quote(o.Name)} UPDATE;"), MaterialIconKind.Update);
                yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
                yield return new("Drop extension…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.Tablespace:
                yield return new("Properties…", () => EditTablespaceAsync(main, node, t, o.Name), MaterialIconKind.Pencil);
                yield return new("Drop…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;

            case ObjectKind.EventTrigger or ObjectKind.Publication or ObjectKind.Subscription or ObjectKind.ForeignServer or ObjectKind.ForeignDataWrapper:
                yield return new("Rename…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox);
                yield return new("Drop…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
                yield break;
        }
    }

    private static IEnumerable<MenuAction> FolderActions(ExplorerNode node, MainViewModel main, DbTarget t)
    {
        var schema = SchemaOf(node);
        var rel = node.Parent?.Object;
        switch (node.FolderKind)
        {
            case "tables": yield return new("Create table…", () => TableDesignerViewModel.OpenAsync(main, t, schema, null), MaterialIconKind.TablePlus); break;
            case "views": yield return new("Create view…", () => CreateViewAsync(main, node, t, schema, false), MaterialIconKind.TableEye); break;
            case "matviews": yield return new("Create materialized view…", () => CreateViewAsync(main, node, t, schema, true), MaterialIconKind.TableRefresh); break;
            case "functions": case "triggerfunctions": yield return new("Create function…", () => NewRoutine(main, t, schema, false), MaterialIconKind.FunctionVariant); break;
            case "procedures": yield return new("Create procedure…", () => NewRoutine(main, t, schema, true), MaterialIconKind.CodeBraces); break;
            case "sequences": yield return new("Create sequence…", () => SequenceFormAsync(main, node, t, schema, null), MaterialIconKind.FormatListNumbered); break;
            case "types":
                yield return new("Create enum type…", () => CreateEnumAsync(main, node, t, schema), MaterialIconKind.FormatListBulleted);
                yield return new("Create domain…", () => CreateDomainAsync(main, node, t, schema), MaterialIconKind.CheckCircle);
                break;
            case "roles": yield return new("Create role…", () => RoleFormAsync(main, node, t, null), MaterialIconKind.AccountPlus); break;
            case "tablespaces": yield return new("Create tablespace…", () => CreateTablespaceAsync(main, node, t), MaterialIconKind.Harddisk); break;
            case "extensions": yield return new("Create extension…", () => CreateExtensionAsync(main, node, t), MaterialIconKind.PuzzlePlus); break;
            case "columns" when rel != null: yield return new("Add column…", () => AddColumnAsync(main, node, t, rel), MaterialIconKind.TableColumnPlusAfter); break;
            case "indexes" when rel != null: yield return new("Create index…", () => CreateIndexAsync(main, node, t, rel), MaterialIconKind.SortAscending); break;
            case "constraints" when rel != null:
                yield return new("Add primary key…", () => AddKeyAsync(main, node, t, rel, true), MaterialIconKind.Key);
                yield return new("Add unique…", () => AddKeyAsync(main, node, t, rel, false), MaterialIconKind.KeyVariant);
                yield return new("Add foreign key…", () => AddForeignKeyAsync(main, node, t, rel), MaterialIconKind.KeyLink);
                yield return new("Add check…", () => AddCheckAsync(main, node, t, rel), MaterialIconKind.CheckCircle);
                break;
            case "triggers" when rel != null: yield return new("Create trigger…", () => CreateTriggerAsync(main, node, t, rel), MaterialIconKind.LightningBolt); break;
            case "policies" when rel != null: yield return new("Create policy…", () => CreatePolicyAsync(main, node, t, rel), MaterialIconKind.ShieldPlus); break;
        }
    }

    private static IEnumerable<MenuAction> Common(ExplorerNode node, MainViewModel main, DbTarget t, DbObject o, bool rename, bool owner, bool comment, bool grant, bool setSchema)
    {
        yield return new("Properties…", () => PropertiesAsync(main, node, t, o), MaterialIconKind.Pencil);
        if (rename) yield return new("Rename…", () => RenameAsync(main, node, t, o), MaterialIconKind.RenameBox, "F2");
        if (setSchema) yield return new("Move to schema…", () => SetSchemaAsync(main, node, t, o), MaterialIconKind.FolderMove);
        if (owner) yield return new("Change owner…", () => OwnerAsync(main, node, t, o), MaterialIconKind.AccountSwitch);
        if (comment) yield return new("Comment…", () => CommentAsync(main, node, t, o), MaterialIconKind.CommentOutline);
        if (grant) yield return new("Grant / revoke…", () => GrantAsync(main, node, t, o), MaterialIconKind.ShieldAccount);
        yield return new("Drop…", () => DropAsync(main, node, t, o), MaterialIconKind.DeleteOutline, Danger: true);
    }

    // ------------------------------------------------------------------ generic forms

    public static async Task RunAsync(MainViewModel main, ExplorerNode node, DbTarget t, string title, string sql)
    {
        var r = await DdlExecutor.ExecuteAsync(t.Server, t.Database, sql);
        if (!r.Success) { await Dialogs.ErrorAsync(title, r.Error ?? "Failed", sql); return; }
        Dialogs.Notify(title + ": done", NotifyLevel.Success);
        await RefreshOwnerAsync(main, node);
    }

    public static Task<bool> RenameAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => FormDialog.ShowAsync(new DdlForm
    {
        Title = $"Rename {DbObject.KindSql(o.Kind).ToLowerInvariant()}", Subtitle = o.Kind == ObjectKind.Column ? $"{o.ParentName}.{o.Name}" : o.DisplayName, Target = t,
        Fields = { new TextField("name", "New name", o.Name) { Required = true } },
        Validate = v => v.S("name").Length == 0 ? "Enter a name." : v.S("name") == o.Name ? "The name is unchanged." : null,
        BuildSql = v => DdlBuilder.Rename(o, v.S("name")),
        ExecuteText = "Rename",
        AfterSuccess = Refresh(main, node, parent: true),
    });

    public static async Task<bool> DropAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var dependents = new List<string>();
        var classOid = CatalogService.CatalogClassOid(o.Kind);
        if (classOid != 0 && o.Oid != 0)
        {
            try { dependents = await new CatalogService(t.Server, t.Database).ListDependentObjectsAsync(classOid, o.Oid); } catch { }
        }
        var fields = new List<FormField>();
        if (dependents.Count > 0)
            fields.Add(new InfoField("deps", $"{dependents.Count} object(s) depend on it and are dropped with CASCADE:\n" + string.Join("\n", dependents.Take(25).Select(d => "• " + d)) + (dependents.Count > 25 ? "\n…" : ""), Warning: true));
        else fields.Add(new InfoField("deps", "No other objects depend on it."));
        if (o.Kind is not (ObjectKind.Role or ObjectKind.Database or ObjectKind.Tablespace or ObjectKind.Policy))
            fields.Add(new CheckField("cascade", "CASCADE (also drop dependent objects)", false));
        if (o.Kind == ObjectKind.Index) fields.Add(new CheckField("concurrently", "CONCURRENTLY (no table lock; runs outside a transaction)", false));
        if (o.Kind == ObjectKind.Database) fields.Add(new CheckField("force", "WITH (FORCE): terminate other connections first", false));
        fields.Add(new TextField("confirm", $"Type {o.Name} to confirm", "") { Placeholder = o.Name });
        var ok = await FormDialog.ShowAsync(new DdlForm
        {
            Title = $"Drop {DbObject.KindSql(o.Kind).ToLowerInvariant()}", Subtitle = o.Kind == ObjectKind.Column ? $"{o.ParentName}.{o.Name}" : o.DisplayName, Target = t, Danger = true,
            Fields = fields, ExecuteText = "Drop",
            Validate = v => v.S("confirm") != o.Name && Dialogs.TestConfirmHandler == null ? $"Type \"{o.Name}\" to confirm." : null,
            BuildSql = v => DdlBuilder.Drop(o, v.B("cascade"), true, v.B("concurrently"), v.B("force")),
            AfterSuccess = async _ =>
            {
                if (o.Kind == ObjectKind.Database) await main.Explorer.RefreshAsync(node.Parent ?? node);
                else await RefreshOwnerAsync(main, node.Parent ?? node);
            },
        });
        if (ok)
            // OIDs repeat across databases (templates, restores): the tab must belong to the same server and database
            foreach (var d in main.Documents.OfType<TableDocumentViewModel>().Where(d => d.Object.Oid == o.Oid && o.Oid != 0 && SameDb(d.Target, t)).ToList())
                await main.CloseDocumentAsync(d);
        return ok;
    }

    private static bool SameDb(DbTarget a, DbTarget b) => a.Profile.Id == b.Profile.Id && a.Database == b.Database;

    public static Task<bool> CommentAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => FormDialog.ShowAsync(new DdlForm
    {
        Title = "Comment", Subtitle = o.DisplayName, Target = t,
        Fields = { new TextField("comment", "Comment (empty removes it)", o.Comment ?? "") { Multiline = true } },
        BuildSql = v => DdlBuilder.Comment(o, v.S("comment")),
        ExecuteText = "Save",
        AfterSuccess = Refresh(main, node, parent: true),
    });

    public static async Task<bool> OwnerAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var roles = await RolesAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Change owner", Subtitle = o.DisplayName, Target = t,
            Fields = { new ChoiceField("role", "New owner", roles, o.Owner ?? roles.FirstOrDefault()) { Editable = true } },
            BuildSql = v => DdlBuilder.ChangeOwner(o, v.S("role")),
            ExecuteText = "Change owner",
            AfterSuccess = Refresh(main, node, parent: true),
        });
    }

    public static async Task<bool> SetSchemaAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var schemas = (await SchemasAsync(t)).Where(s => s != o.Schema).ToList();
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Move to schema", Subtitle = o.DisplayName, Target = t,
            Fields = { new ChoiceField("schema", "Target schema", schemas) },
            BuildSql = v => DdlBuilder.SetSchema(o, v.S("schema")),
            ExecuteText = "Move",
            AfterSuccess = async _ => { await main.Explorer.RefreshAsync(node.Ancestors().First(a => a.Type == NodeType.Database)); },
        });
    }

    public static async Task<bool> GrantAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o)
    {
        var roles = new List<string> { "PUBLIC" };
        roles.AddRange(await RolesAsync(t));
        var privs = DdlBuilder.PrivilegesFor(o.Kind);
        List<string> cols = o.IsTableLike ? await ColumnsAsync(t, o.Oid) : new();
        var fields = new List<FormField>
        {
            new ChoiceField("mode", "Action", new[] { "GRANT", "REVOKE" }),
            new ChoiceField("grantee", "Role", roles, roles.Count > 1 ? roles[1] : "PUBLIC") { Editable = true },
            new MultiCheckField("privs", "Privileges", privs.Append("ALL PRIVILEGES").ToList(), new[] { privs[0] }),
            new CheckField("option", "WITH GRANT OPTION / CASCADE on revoke", false),
        };
        if (cols.Count > 0) fields.Add(new MultiCheckField("cols", "Only these columns (optional, SELECT/INSERT/UPDATE/REFERENCES)", cols));
        if (o.Kind == ObjectKind.Schema)
        {
            fields.Add(new CheckField("alltables", "Also grant SELECT on all existing tables in the schema", false));
            fields.Add(new CheckField("default", "Also grant SELECT on tables created in the future (default privileges)", false));
        }
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Grant / revoke privileges", Subtitle = o.DisplayName, Target = t, Fields = fields, ExecuteText = "Apply",
            Validate = v => v.L("privs").Count == 0 ? "Choose at least one privilege." : null,
            BuildSql = v =>
            {
                var p = v.L("privs").Contains("ALL PRIVILEGES") ? new List<string> { "ALL PRIVILEGES" } : v.L("privs");
                var sql = v.S("mode") == "REVOKE"
                    ? DdlBuilder.Revoke(o, p, v.S("grantee"), v.B("option"))
                    : DdlBuilder.Grant(o, p, v.S("grantee"), v.B("option"), v.L("cols"));
                if (o.Kind == ObjectKind.Schema && v.S("mode") == "GRANT")
                {
                    if (v.B("alltables")) sql += "\n" + DdlBuilder.GrantAllInSchema(o.Name, "TABLES", new[] { "SELECT" }, v.S("grantee"));
                    if (v.B("default")) sql += "\n" + DdlBuilder.DefaultPrivileges(o.Name, null, "TABLES", new[] { "SELECT" }, v.S("grantee"));
                }
                return sql;
            },
        });
    }

    // ------------------------------------------------------------------ create forms

    public static async Task<bool> CreateDatabaseAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var roles = await RolesAsync(t);
        var spaces = await Core.Ddl.PropertiesSql.ListTablespaceNamesAsync(t.Server, t.Profile.Database);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create database", Target = t, Database = t.Profile.Database,
            Fields =
            {
                new TextField("name", "Name") { Required = true },
                new ChoiceField("owner", "Owner", roles, t.Server.CurrentUser) { Editable = true },
                new ChoiceField("template", "Template", new[] { "template1", "template0" }),
                new ChoiceField("encoding", "Encoding", new[] { "UTF8", "LATIN1", "SQL_ASCII", "WIN1252" }),
                new TextField("collate", "LC_COLLATE (optional; requires template0 if different)") { Placeholder = "en_US.UTF-8" },
                new TextField("ctype", "LC_CTYPE (optional)"),
                new ChoiceField("tablespace", "Default tablespace", spaces, "pg_default") { Help = "Where the database's tables and indexes are stored unless they name another tablespace." },
                new TextField("limit", "Connection limit", "-1"),
                new TextField("comment", "Comment"),
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v => DdlBuilder.CreateDatabase(new DatabaseDef
            {
                Name = v.S("name"), Owner = v.N("owner"), Template = v.N("template"), Encoding = v.N("encoding"), Collate = v.N("collate"), Ctype = v.N("ctype"),
                ConnectionLimit = v.Int("limit", -1), Comment = v.N("comment"), Tablespace = v.S("tablespace") is "pg_default" or "" ? null : v.S("tablespace"),
            }),
            ExecuteText = "Create",
            AfterSuccess = async _ => await main.Explorer.RefreshAsync(node.Type == NodeType.Connection ? node : node.Ancestors().Last()),
        });
    }

    public static async Task<bool> CreateSchemaAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var roles = await RolesAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create schema", Target = t,
            Fields = { new TextField("name", "Name") { Required = true }, new ChoiceField("owner", "Owner", roles, t.Server.CurrentUser) { Editable = true }, new TextField("comment", "Comment") },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v => DdlBuilder.CreateSchema(v.S("name"), v.N("owner"), v.N("comment")),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> CreateExtensionAsync(MainViewModel main, ExplorerNode node, DbTarget t)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var available = await cat.WithConnAsync(c => Db.QueryAsync(c, "select name || ' ' || coalesce(default_version, '') || coalesce(' — ' || comment, '') from pg_available_extensions where installed_version is null order by name", r => r.S(0), default));
        var schemas = await SchemasAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create extension", Target = t, Width = 680,
            Fields =
            {
                new ChoiceField("ext", "Extension", available) { Editable = true },
                new ChoiceField("schema", "Schema", schemas.Prepend("(default)").ToList(), "(default)"),
                new CheckField("cascade", "CASCADE (install required extensions too)", true),
            },
            BuildSql = v => DdlBuilder.CreateExtension(v.S("ext").Split(' ')[0], v.S("schema") == "(default)" ? null : v.N("schema"), null, v.B("cascade")),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> RoleFormAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject? existing)
    {
        RoleDef current = new();
        if (existing != null)
        {
            current = (await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.QueryAsync(c,
                "select rolcanlogin, rolsuper, rolcreatedb, rolcreaterole, rolinherit, rolreplication, rolbypassrls, rolconnlimit, rolvaliduntil::text, shobj_description(oid, 'pg_authid') from pg_roles where rolname = $1",
                r => new RoleDef { Name = existing.Name, Login = r.B(0), Superuser = r.B(1), CreateDb = r.B(2), CreateRole = r.B(3), Inherit = r.B(4), Replication = r.B(5), BypassRls = r.B(6), ConnectionLimit = r.GetInt32(7), ValidUntil = r.Str(8), Comment = r.Str(9) },
                default, existing.Name))).Single();
        }
        var roles = await RolesAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = existing == null ? "Create role" : "Edit role", Subtitle = existing?.Name, Target = t,
            Fields =
            {
                new TextField("name", "Name", current.Name) { Required = true, VisibleWhen = _ => existing == null },
                new TextField("password", existing == null ? "Password" : "New password (leave empty to keep)") { Password = true },
                new CheckField("login", "Can log in (LOGIN)", current.Login),
                new CheckField("superuser", "Superuser", current.Superuser),
                new CheckField("createdb", "Can create databases", current.CreateDb),
                new CheckField("createrole", "Can create roles", current.CreateRole),
                new CheckField("inherit", "Inherit privileges of member roles", current.Inherit),
                new CheckField("replication", "Replication", current.Replication),
                new CheckField("bypassrls", "Bypass row level security", current.BypassRls),
                new TextField("limit", "Connection limit (-1 = unlimited)", current.ConnectionLimit.ToString()),
                new TextField("until", "Valid until (timestamp, optional)", current.ValidUntil is "infinity" ? "" : current.ValidUntil ?? ""),
                new MultiCheckField("memberof", "Member of", roles.Where(r => r != current.Name).ToList()) { VisibleWhen = _ => existing == null, Columns = 2 },
                new TextField("comment", "Comment", current.Comment ?? ""),
            },
            Validate = v => existing == null && v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v =>
            {
                var def = new RoleDef
                {
                    Name = existing?.Name ?? v.S("name"), Password = v.N("password"), Login = v.B("login"), Superuser = v.B("superuser"), CreateDb = v.B("createdb"),
                    CreateRole = v.B("createrole"), Inherit = v.B("inherit"), Replication = v.B("replication"), BypassRls = v.B("bypassrls"),
                    ConnectionLimit = v.Int("limit", -1), ValidUntil = v.N("until"), MemberOf = v.L("memberof"), Comment = v.S("comment"),
                };
                return existing == null ? DdlBuilder.CreateRole(def) : DdlBuilder.AlterRole(def, current);
            },
            ExecuteText = existing == null ? "Create" : "Save",
            AfterSuccess = async _ =>
            {
                var folder = node.Type == NodeType.Folder ? node : node.Type == NodeType.Connection ? node.Children?.FirstOrDefault(c => c.FolderKind == "roles") : node.Parent;
                if (folder != null) await main.Explorer.RefreshAsync(folder);
            },
        });
    }

    public static async Task<bool> SequenceFormAsync(MainViewModel main, ExplorerNode node, DbTarget t, string schema, DbObject? existing)
    {
        SequenceDef cur = new() { Schema = schema };
        if (existing != null)
            cur = (await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.QueryAsync(c,
                "select format_type(seqtypid, null), seqincrement, seqmin, seqmax, seqstart, seqcache, seqcycle from pg_sequence where seqrelid = $1",
                r => new SequenceDef { Schema = existing.Schema, Name = existing.Name, Type = r.S(0), Increment = r.L(1), Min = r.L(2), Max = r.L(3), Start = r.L(4), Cache = r.L(5), Cycle = r.B(6) }, default, existing.Oid))).Single();
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = existing == null ? "Create sequence" : "Alter sequence", Subtitle = existing?.QualifiedName ?? $"in schema {schema}", Target = t,
            Fields =
            {
                new TextField("name", "Name", cur.Name) { Required = true, VisibleWhen = _ => existing == null },
                new ChoiceField("type", "Type", new[] { "bigint", "integer", "smallint" }, cur.Type),
                new TextField("inc", "Increment by", cur.Increment.ToString()),
                new TextField("min", "Min value (empty = default)", existing != null ? cur.Min?.ToString() ?? "" : ""),
                new TextField("max", "Max value (empty = default)", existing != null ? cur.Max?.ToString() ?? "" : ""),
                new TextField("start", existing == null ? "Start with" : "Restart with (optional)", existing == null ? "1" : ""),
                new TextField("cache", "Cache", cur.Cache.ToString()),
                new CheckField("cycle", "Cycle", cur.Cycle),
            },
            Validate = v => existing == null && v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v =>
            {
                var d = new SequenceDef { Schema = schema, Name = existing?.Name ?? v.S("name"), Type = v.S("type"), Increment = v.Long("inc") ?? 1, Min = v.Long("min"), Max = v.Long("max"), Start = v.Long("start"), Cache = v.Long("cache") ?? 1, Cycle = v.B("cycle") };
                return existing == null ? DdlBuilder.CreateSequence(d) : DdlBuilder.AlterSequence(d, v.Long("start"));
            },
            ExecuteText = existing == null ? "Create" : "Save",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static Task<bool> CreateViewAsync(MainViewModel main, ExplorerNode node, DbTarget t, string schema, bool materialized) => FormDialog.ShowAsync(new DdlForm
    {
        Title = materialized ? "Create materialized view" : "Create view", Subtitle = $"in schema {schema}", Target = t, Width = 760,
        Fields =
        {
            new TextField("name", "Name") { Required = true },
            new TextField("query", "Query", "SELECT\n    *\nFROM ") { Multiline = true, Mono = true },
            new ChoiceField("check", "Check option", new[] { "(none)", "LOCAL", "CASCADED" }) { VisibleWhen = _ => !materialized },
            new CheckField("barrier", "security_barrier", false) { VisibleWhen = _ => !materialized },
            new CheckField("data", "WITH DATA (populate now)", true) { VisibleWhen = _ => materialized },
        },
        Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
        BuildSql = v => DdlBuilder.CreateView(Ident.Qualified(schema, v.S("name")), v.S("query"), true, materialized, v.S("check") == "(none)" ? null : v.N("check"), v.B("barrier"), v.B("data")),
        ExecuteText = "Create",
        AfterSuccess = Refresh(main, node),
    });

    private static Task NewRoutine(MainViewModel main, DbTarget t, string schema, bool procedure)
    {
        main.OpenQuery(t.Profile, t.Database, DdlBuilder.CreateFunctionTemplate(schema, procedure ? "new_procedure" : "new_function", "plpgsql", procedure), procedure ? "New procedure" : "New function");
        return Task.CompletedTask;
    }

    public static Task<bool> CreateEnumAsync(MainViewModel main, ExplorerNode node, DbTarget t, string schema) => FormDialog.ShowAsync(new DdlForm
    {
        Title = "Create enum type", Subtitle = $"in schema {schema}", Target = t,
        Fields = { new TextField("name", "Name") { Required = true }, new TextField("labels", "Values (one per line)", "") { Multiline = true } },
        Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
        BuildSql = v => DdlBuilder.CreateEnum(Ident.Qualified(schema, v.S("name")), v.S("labels").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0)),
        ExecuteText = "Create",
        AfterSuccess = Refresh(main, node),
    });

    public static async Task<bool> AddEnumValueAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject type)
    {
        var labels = await new CatalogService(t.Server, t.Database).WithConnAsync(c => Db.QueryAsync(c, "select enumlabel from pg_enum where enumtypid = $1 order by enumsortorder", r => r.S(0), default, type.Oid));
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Add enum value", Subtitle = type.QualifiedName + ": " + string.Join(", ", labels), Target = t,
            Fields = { new TextField("label", "New value") { Required = true }, new ChoiceField("pos", "Position", labels.Select(l => "after " + l).Prepend("at the end").Concat(labels.Select(l => "before " + l)).ToList(), "at the end") },
            Validate = v => v.S("label").Length == 0 ? "Enter a value." : null,
            BuildSql = v =>
            {
                var pos = v.S("pos");
                return DdlBuilder.AddEnumValue(type.QualifiedName, v.S("label"), pos.StartsWith("before ") ? pos[7..] : null, pos.StartsWith("after ") ? pos[6..] : null);
            },
            ExecuteText = "Add",
            AfterSuccess = Refresh(main, node, parent: true),
        });
    }

    public static async Task<bool> CreateDomainAsync(MainViewModel main, ExplorerNode node, DbTarget t, string schema)
    {
        var types = await TypesAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create domain", Subtitle = $"in schema {schema}", Target = t,
            Fields =
            {
                new TextField("name", "Name") { Required = true },
                new ChoiceField("type", "Base type", types, "text") { Editable = true },
                new CheckField("notnull", "NOT NULL", false),
                new TextField("default", "Default (expression)"),
                new TextField("check", "Check (use VALUE)") { Placeholder = "VALUE ~ '^[A-Z]{3}$'", Mono = true },
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v => DdlBuilder.CreateDomain(Ident.Qualified(schema, v.S("name")), v.S("type"), v.B("notnull"), v.N("default"), v.N("check")),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> AddColumnAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table)
    {
        var types = await TypesAsync(t);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Add column", Subtitle = table.QualifiedName, Target = t,
            Fields =
            {
                new TextField("name", "Name") { Required = true },
                new ChoiceField("type", "Type", types, "text") { Editable = true },
                new CheckField("notnull", "NOT NULL", false),
                new TextField("default", "Default (expression)") { Help = "Adding NOT NULL to a table with rows needs a default." },
                new ChoiceField("identity", "Identity", new[] { "(none)", "ALWAYS", "BY DEFAULT" }),
                new CheckField("unique", "UNIQUE", false),
                new TextField("comment", "Comment"),
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v =>
            {
                var c = new ColumnDef { Name = v.S("name"), Type = v.S("type"), NotNull = v.B("notnull"), Default = v.N("default"), Unique = v.B("unique"), Identity = v.S("identity") switch { "ALWAYS" => "a", "BY DEFAULT" => "d", _ => "" }, Comment = v.N("comment") };
                var sql = $"ALTER TABLE {table.QualifiedName} ADD COLUMN {DdlBuilder.ColumnSql(c, false)};";
                if (c.Comment != null) sql += $"\nCOMMENT ON COLUMN {table.QualifiedName}.{Ident.Quote(c.Name)} IS {Ident.Literal(c.Comment)};";
                return sql;
            },
            ExecuteText = "Add",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> AlterColumnAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject column)
    {
        var cat = new CatalogService(t.Server, t.Database);
        var info = (await cat.ListColumnsAsync(column.ParentOid)).First(c => c.Name == column.Name);
        var types = await TypesAsync(t);
        var table = Ident.Qualified(column.Schema, column.ParentName!);
        var col = Ident.Quote(column.Name);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Alter column", Subtitle = $"{column.ParentName}.{column.Name}", Target = t,
            Fields =
            {
                new ChoiceField("type", "Type", types, info.DataType) { Editable = true },
                new TextField("using", "USING expression (for type changes)", $"{col}::{info.DataType}") { Mono = true },
                new CheckField("notnull", "NOT NULL", info.NotNull),
                new TextField("default", "Default (expression, empty = none)", info.Identity == "" && info.Generated == "" ? info.Default ?? "" : ""),
            },
            BuildSql = v =>
            {
                var list = new List<string>();
                if (!string.Equals(v.S("type"), info.DataType, StringComparison.OrdinalIgnoreCase))
                {
                    var usingExpr = v.S("using").Replace("::" + info.DataType, "::" + v.S("type"));
                    list.Add($"ALTER TABLE {table} ALTER COLUMN {col} TYPE {v.S("type")} USING {usingExpr};");
                }
                if (v.B("notnull") != info.NotNull) list.Add($"ALTER TABLE {table} ALTER COLUMN {col} {(v.B("notnull") ? "SET" : "DROP")} NOT NULL;");
                if (info.Identity == "" && info.Generated == "" && v.S("default") != (info.Default ?? ""))
                    list.Add(v.S("default").Length == 0 ? $"ALTER TABLE {table} ALTER COLUMN {col} DROP DEFAULT;" : $"ALTER TABLE {table} ALTER COLUMN {col} SET DEFAULT {v.S("default")};");
                return list.Count == 0 ? "-- no changes" : string.Join("\n", list);
            },
            ExecuteText = "Apply",
            AfterSuccess = Refresh(main, node, parent: true),
        });
    }

    public static async Task<bool> CreateIndexAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table)
    {
        var cols = await ColumnsAsync(t, table.Oid);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create index", Subtitle = table.QualifiedName, Target = t, Width = 680,
            Fields =
            {
                new TextField("name", "Name (optional)") { Placeholder = $"{table.Name}_..._idx" },
                new MultiCheckField("cols", "Columns (in click order)", cols),
                new TextField("expr", "Or key expressions", "") { Placeholder = "lower(email), created_at DESC NULLS LAST", Mono = true },
                new ChoiceField("method", "Method", new[] { "btree", "hash", "gin", "gist", "brin", "spgist" }),
                new CheckField("unique", "UNIQUE", false),
                new CheckField("concurrently", "CONCURRENTLY (no write lock; recommended on busy tables)", true),
                new MultiCheckField("include", "INCLUDE (covering columns)", cols),
                new TextField("where", "WHERE (partial index)") { Mono = true },
            },
            Validate = v => v.L("cols").Count == 0 && v.S("expr").Length == 0 ? "Pick columns or enter key expressions." : null,
            BuildSql = v => DdlBuilder.CreateIndex(new IndexDef
            {
                Name = v.N("name"), Table = table.QualifiedName,
                Keys = v.S("expr").Length > 0 ? new List<string> { v.S("expr") } : v.L("cols").Select(Ident.Quote).ToList(),
                Method = v.S("method"), Unique = v.B("unique"), Concurrently = v.B("concurrently"), Include = v.L("include"), Where = v.N("where"),
            }),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> AddKeyAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table, bool primary)
    {
        var cols = await ColumnsAsync(t, table.Oid);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = primary ? "Add primary key" : "Add unique constraint", Subtitle = table.QualifiedName, Target = t,
            Fields = { new TextField("name", "Constraint name (optional)"), new MultiCheckField("cols", "Columns", cols), new CheckField("nnd", "NULLS NOT DISTINCT (PostgreSQL 15+)", false) { VisibleWhen = _ => !primary } },
            Validate = v => v.L("cols").Count == 0 ? "Pick at least one column." : null,
            BuildSql = v => primary ? DdlBuilder.AddPrimaryKey(table.QualifiedName, v.N("name"), v.L("cols")) : DdlBuilder.AddUnique(table.QualifiedName, v.N("name"), v.L("cols"), v.B("nnd")),
            ExecuteText = "Add",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static Task<bool> AddCheckAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table) => FormDialog.ShowAsync(new DdlForm
    {
        Title = "Add check constraint", Subtitle = table.QualifiedName, Target = t,
        Fields = { new TextField("name", "Constraint name (optional)"), new TextField("expr", "Expression") { Mono = true, Placeholder = "price >= 0" }, new CheckField("notvalid", "NOT VALID (skip checking existing rows now)", false) },
        Validate = v => v.S("expr").Length == 0 ? "Enter an expression." : null,
        BuildSql = v => DdlBuilder.AddCheck(table.QualifiedName, v.N("name"), v.S("expr"), v.B("notvalid")),
        ExecuteText = "Add",
        AfterSuccess = Refresh(main, node),
    });

    public static async Task<bool> AddForeignKeyAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table)
    {
        var cols = await ColumnsAsync(t, table.Oid);
        var tables = await TablesAsync(t);
        var actions = new[] { "NO ACTION", "RESTRICT", "CASCADE", "SET NULL", "SET DEFAULT" };
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Add foreign key", Subtitle = table.QualifiedName, Target = t, Width = 680,
            Fields =
            {
                new TextField("name", "Constraint name (optional)"),
                new MultiCheckField("cols", "Columns", cols),
                new ChoiceField("ref", "References table", tables, "") { Editable = true },
                new TextField("refcols", "Referenced columns (comma separated; empty = primary key)"),
                new ChoiceField("ondelete", "ON DELETE", actions),
                new ChoiceField("onupdate", "ON UPDATE", actions),
                new CheckField("deferrable", "DEFERRABLE INITIALLY DEFERRED", false),
                new CheckField("notvalid", "NOT VALID (skip checking existing rows now)", false),
            },
            Validate = v => v.L("cols").Count == 0 ? "Pick the referencing columns." : v.S("ref").Length == 0 ? "Choose the referenced table." : null,
            BuildSql = v => DdlBuilder.AddForeignKey(table.QualifiedName, new ForeignKeyDef
            {
                Name = v.N("name"), Columns = v.L("cols"), RefTable = tables.Contains(v.S("ref")) ? v.S("ref") : QuoteTyped(v.S("ref")),
                RefColumns = v.S("refcols").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                OnDelete = v.S("ondelete"), OnUpdate = v.S("onupdate"), Deferrable = v.B("deferrable"), InitiallyDeferred = v.B("deferrable"), NotValid = v.B("notvalid"),
            }),
            ExecuteText = "Add",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> CreateTriggerAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table)
    {
        var fns = await TriggerFunctionsAsync(t);
        var cols = await ColumnsAsync(t, table.Oid);
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create trigger", Subtitle = table.QualifiedName, Target = t,
            Fields =
            {
                new TextField("name", "Name") { Required = true },
                new ChoiceField("timing", "Timing", table.Kind == ObjectKind.View ? new[] { "INSTEAD OF" } : new[] { "BEFORE", "AFTER" }),
                new MultiCheckField("events", "Events", new[] { "INSERT", "UPDATE", "DELETE", "TRUNCATE" }, new[] { "INSERT" }) { Columns = 4 },
                new MultiCheckField("upcols", "UPDATE OF columns (optional)", cols),
                new ChoiceField("level", "For each", new[] { "ROW", "STATEMENT" }),
                new ChoiceField("fn", "Trigger function", fns) { Editable = true, Help = fns.Count == 0 ? "No trigger functions yet: create one returning trigger first." : null },
                new TextField("when", "WHEN condition (optional)") { Mono = true, Placeholder = "OLD.* IS DISTINCT FROM NEW.*" },
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : v.S("fn").Length == 0 ? "Choose a trigger function." : v.L("events").Count == 0 ? "Pick at least one event." : null,
            BuildSql = v => DdlBuilder.CreateTrigger(new TriggerDef
            {
                Name = v.S("name"), Table = table.QualifiedName, Timing = v.S("timing"), Events = v.L("events"), UpdateColumns = v.L("upcols"),
                ForEachRow = v.S("level") == "ROW", Function = v.S("fn").Replace("()", ""), When = v.N("when"),
            }),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    public static async Task<bool> CreatePolicyAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table)
    {
        var roles = new List<string> { "PUBLIC", "CURRENT_USER" };
        roles.AddRange(await RolesAsync(t));
        return await FormDialog.ShowAsync(new DdlForm
        {
            Title = "Create policy", Subtitle = table.QualifiedName, Target = t,
            Fields =
            {
                new TextField("name", "Name") { Required = true },
                new ChoiceField("cmd", "Command", new[] { "ALL", "SELECT", "INSERT", "UPDATE", "DELETE" }),
                new ChoiceField("type", "Type", new[] { "PERMISSIVE", "RESTRICTIVE" }),
                new MultiCheckField("roles", "Roles", roles, new[] { "PUBLIC" }),
                new TextField("using", "USING (rows visible / affected)") { Mono = true, Placeholder = "owner_id = current_setting('app.user_id')::int" },
                new TextField("check", "WITH CHECK (rows allowed to be written)") { Mono = true },
                new CheckField("enable", "Also enable row level security on the table", true),
            },
            Validate = v => v.S("name").Length == 0 ? "Enter a name." : null,
            BuildSql = v => DdlBuilder.CreatePolicy(new PolicyDef
            {
                Name = v.S("name"), Table = table.QualifiedName, Command = v.S("cmd"), Permissive = v.S("type") == "PERMISSIVE", Roles = v.L("roles"), Using = v.N("using"), WithCheck = v.N("check"),
            }) + (v.B("enable") ? "\n" + DdlBuilder.SetRowLevelSecurity(table.QualifiedName, true, false) : ""),
            ExecuteText = "Create",
            AfterSuccess = Refresh(main, node),
        });
    }

    /// <summary>A table name typed by hand ("Sales.Orders") becomes a properly quoted qualified name; already quoted text is kept.</summary>
    private static string QuoteTyped(string text) =>
        text.Contains('"') || !Ident.TryParseQualified(text, out var schema, out var name) ? text : Ident.Qualified(schema, name);

    public static Task<bool> TruncateAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject table) => FormDialog.ShowAsync(new DdlForm
    {
        Title = "Truncate table", Subtitle = table.QualifiedName, Target = t, Danger = true,
        Fields =
        {
            new InfoField("warn", "TRUNCATE removes every row immediately and cannot be filtered.", Warning: true),
            new CheckField("restart", "RESTART IDENTITY (reset sequences)", false),
            new CheckField("cascade", "CASCADE (also truncate tables referencing it)", false),
            new TextField("confirm", $"Type {table.Name} to confirm"),
        },
        Validate = v => v.S("confirm") != table.Name && Dialogs.TestConfirmHandler == null ? $"Type \"{table.Name}\" to confirm." : null,
        BuildSql = v => DdlBuilder.Truncate(new[] { table }, v.B("restart"), v.B("cascade")),
        ExecuteText = "Truncate",
        AfterSuccess = async _ =>
        {
            foreach (var d in main.Documents.OfType<TableDocumentViewModel>().Where(d => d.Object.Oid == table.Oid && SameDb(d.Target, t)).ToList()) await d.LoadAsync();
        },
    });
}
