using DbMaster.App.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Sql;
using Material.Icons;

namespace DbMaster.App.ViewModels;

/// <summary>Context menus and default (double-click / Enter) actions for explorer nodes.</summary>
public static class ExplorerActions
{
    /// <summary>Later phases append their own menu items here.</summary>
    public static List<Func<ExplorerNode, MainViewModel, IEnumerable<MenuAction>>> Extensions { get; } = new();

    public static async Task DefaultAsync(ExplorerNode node, MainViewModel main)
    {
        switch (node.Type)
        {
            case NodeType.Connection:
            case NodeType.Database:
            case NodeType.Folder:
                await main.Explorer.ToggleAsync(node);
                break;
            case NodeType.Object when node.Object is { } o && node.Target is { } t:
                if (o.IsRelation) await main.OpenTableAsync(t, o);
                else if (o.Kind is ObjectKind.Schema) await main.Explorer.ToggleAsync(node);
                else if (o.Kind is ObjectKind.Column && o.ParentOid != 0)
                {
                    var rel = await new CatalogService(t.Server, t.Database).ResolveRelationAsync(o.ParentOid);
                    if (rel != null) await main.OpenTableAsync(t, rel);
                }
                else await main.OpenObjectAsync(t, o);
                break;
        }
    }

    public static List<MenuAction> Build(ExplorerNode node, MainViewModel main)
    {
        var list = new List<MenuAction>();
        var p = node.Profile;
        switch (node.Type)
        {
            case NodeType.Connection:
                if (node.IsConnected)
                {
                    list.Add(new("New query", () => { main.OpenQuery(p, p.Database, ""); return Task.CompletedTask; }, MaterialIconKind.CodeTags, "Ctrl+T"));
                    list.Add(new("Refresh", () => main.Explorer.RefreshAsync(node), MaterialIconKind.Refresh, "F5"));
                    list.Add(new("Disconnect", () => main.Explorer.DisconnectAsync(node), MaterialIconKind.PowerPlugOff));
                }
                else list.Add(new("Connect", () => main.Explorer.ExpandAsync(node), MaterialIconKind.PowerPlug));
                list.Add(MenuAction.Separator);
                list.Add(new("Edit connection…", () => main.EditConnectionAsync(p), MaterialIconKind.Pencil));
                list.Add(new("Duplicate", () => { main.DuplicateConnection(p); return Task.CompletedTask; }, MaterialIconKind.ContentCopy));
                list.Add(new("Copy connection URL", () => Dialogs.CopyTextAsync($"postgresql://{Uri.EscapeDataString(p.Username)}@{p.Host}:{p.Port}/{Uri.EscapeDataString(p.Database)}"), MaterialIconKind.LinkVariant));
                list.Add(MenuAction.Separator);
                list.Add(new("Delete connection", () => main.DeleteConnectionAsync(p), MaterialIconKind.DeleteOutline, Danger: true));
                break;

            case NodeType.Database:
                list.Add(new("New query", () => { main.OpenQuery(p, node.Database, ""); return Task.CompletedTask; }, MaterialIconKind.CodeTags, "Ctrl+T"));
                list.Add(new("Refresh", () => main.Explorer.RefreshAsync(node), MaterialIconKind.Refresh, "F5"));
                list.Add(new("Properties", () => node.Target is { } t ? main.OpenObjectAsync(t, node.Object!) : Task.CompletedTask, MaterialIconKind.InformationOutline));
                list.Add(new("Copy name", () => Dialogs.CopyTextAsync(node.Database!), MaterialIconKind.ContentCopy));
                break;

            case NodeType.Folder:
                list.Add(new("Refresh", () => main.Explorer.RefreshAsync(node.Parent ?? node), MaterialIconKind.Refresh, "F5"));
                list.Add(new("New query", () => { main.OpenQuery(p, node.Database, ""); return Task.CompletedTask; }, MaterialIconKind.CodeTags));
                break;

            case NodeType.Object when node.Object is { } o:
                var t2 = node.Target;
                if (o.IsRelation)
                {
                    list.Add(new("Open data", () => t2 != null ? main.OpenTableAsync(t2, o) : Task.CompletedTask, MaterialIconKind.TableEye, "Enter"));
                    list.Add(new("Open structure", async () => { if (t2 == null) return; await main.OpenTableAsync(t2, o); if (main.ActiveDocument is TableDocumentViewModel d) d.SelectedTab = 1; }, MaterialIconKind.TableColumn));
                    list.Add(new("Query this " + (o.Kind is ObjectKind.View or ObjectKind.MaterializedView ? "view" : "table"), () => { main.OpenQuery(p, node.Database, $"SELECT *\nFROM {o.QualifiedName}\nLIMIT 100;"); return Task.CompletedTask; }, MaterialIconKind.CodeTags));
                    list.Add(MenuAction.Sub("Generate SQL", MaterialIconKind.CodeBraces,
                        new("SELECT", () => ScriptAsync(node, main, "select"), MaterialIconKind.CodeTags),
                        new("INSERT", () => ScriptAsync(node, main, "insert"), MaterialIconKind.TablePlus),
                        new("UPDATE", () => ScriptAsync(node, main, "update"), MaterialIconKind.TableEdit),
                        new("DELETE", () => ScriptAsync(node, main, "delete"), MaterialIconKind.TableMinus),
                        MenuAction.Separator,
                        new("DDL (CREATE)", () => ScriptAsync(node, main, "ddl"), MaterialIconKind.FileDocumentOutline)));
                    list.Add(new("Count rows", async () =>
                    {
                        if (t2 == null) return;
                        var n = await new CatalogService(t2.Server, t2.Database).ExactCountAsync(o.QualifiedName, null);
                        node.Detail = n.ToString("N0");
                        Dialogs.Notify($"{o.QualifiedName}: {n:N0} rows", NotifyLevel.Info);
                    }, MaterialIconKind.Counter));
                }
                else if (o.Kind == ObjectKind.Schema)
                {
                    list.Add(new("New query", () => { main.OpenQuery(p, node.Database, $"SET search_path TO {Ident.Quote(o.Name)}, public;\n\n"); return Task.CompletedTask; }, MaterialIconKind.CodeTags));
                    list.Add(new("Properties", () => t2 != null ? main.OpenObjectAsync(t2, o) : Task.CompletedTask, MaterialIconKind.InformationOutline));
                }
                else if (o.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction or ObjectKind.TriggerFunction)
                {
                    list.Add(new("Open definition", () => t2 != null ? main.OpenObjectAsync(t2, o) : Task.CompletedTask, MaterialIconKind.FileDocumentOutline, "Enter"));
                    if (o.Kind != ObjectKind.TriggerFunction && o.Kind != ObjectKind.Aggregate)
                        list.Add(new(o.Kind == ObjectKind.Procedure ? "Call…" : "Execute…", () =>
                        {
                            var args = string.Join(", ", (o.Arguments ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(a => "/* " + a.Trim() + " */ NULL"));
                            main.OpenQuery(p, node.Database, o.Kind == ObjectKind.Procedure ? $"CALL {o.QualifiedName}({args});" : $"SELECT * FROM {o.QualifiedName}({args});");
                            return Task.CompletedTask;
                        }, MaterialIconKind.Play));
                }
                else if (o.Kind != ObjectKind.Column)
                {
                    list.Add(new("Open definition", () => t2 != null ? main.OpenObjectAsync(t2, o) : Task.CompletedTask, MaterialIconKind.FileDocumentOutline, "Enter"));
                }
                list.Add(MenuAction.Separator);
                list.Add(new("Copy name", () => Dialogs.CopyTextAsync(o.Kind == ObjectKind.Column ? Ident.Quote(o.Name) : o.IsRoutine ? o.Signature : o.QualifiedName), MaterialIconKind.ContentCopy, "Ctrl+C"));
                if (o.Kind is not (ObjectKind.Column or ObjectKind.Policy))
                    list.Add(new("Copy DDL", async () =>
                    {
                        if (t2 == null) return;
                        await Dialogs.CopyTextAsync(await new DdlGenerator(new CatalogService(t2.Server, t2.Database)).GenerateAsync(o));
                        Dialogs.Notify("DDL copied", NotifyLevel.Success);
                    }, MaterialIconKind.FileDocumentOutline));
                if (o.IsRelation || o.Kind == ObjectKind.Schema)
                    list.Add(new("Refresh", () => main.Explorer.RefreshAsync(node), MaterialIconKind.Refresh, "F5"));
                break;
        }
        foreach (var ext in Extensions)
        {
            var extra = ext(node, main).ToList();
            if (extra.Count == 0) continue;
            if (list.Count > 0 && !list[^1].IsSeparator) list.Add(MenuAction.Separator);
            list.AddRange(extra);
        }
        while (list.Count > 0 && list[^1].IsSeparator) list.RemoveAt(list.Count - 1);
        return list;
    }

    public static async Task ScriptAsync(ExplorerNode node, MainViewModel main, string kind)
    {
        var o = node.Object!;
        var t = node.Target;
        if (t == null) return;
        var cat = new CatalogService(t.Server, t.Database);
        string sql;
        if (kind == "ddl") sql = await new DdlGenerator(cat).GenerateAsync(o);
        else
        {
            var cols = await cat.ListColumnsAsync(o.Oid);
            var key = cols.Where(c => c.IsPrimaryKey).ToList();
            if (key.Count == 0) key = cols.Take(1).ToList();
            var writable = cols.Where(c => c.Generated == "" && c.Identity != "a").ToList();
            sql = kind switch
            {
                "select" => $"SELECT {string.Join(",\n       ", cols.Select(c => Ident.Quote(c.Name)))}\nFROM {o.QualifiedName}\nLIMIT 100;",
                "insert" => $"INSERT INTO {o.QualifiedName} ({string.Join(", ", writable.Select(c => Ident.Quote(c.Name)))})\nVALUES ({string.Join(", ", writable.Select(c => $"/* {c.Name} {c.DataType} */ " + (c.Default != null ? "DEFAULT" : "NULL")))});",
                "update" => $"UPDATE {o.QualifiedName}\nSET {string.Join(",\n    ", writable.Where(c => !c.IsPrimaryKey).Select(c => $"{Ident.Quote(c.Name)} = NULL /* {c.DataType} */"))}\nWHERE {string.Join(" AND ", key.Select(c => $"{Ident.Quote(c.Name)} = NULL /* {c.DataType} */"))};",
                _ => $"DELETE FROM {o.QualifiedName}\nWHERE {string.Join(" AND ", key.Select(c => $"{Ident.Quote(c.Name)} = NULL /* {c.DataType} */"))};",
            };
        }
        main.OpenQuery(t.Profile, t.Database, sql);
    }
}
