using System.Collections.ObjectModel;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DbMaster.Wpf.Services;
using DbMaster.Core.Catalog;
using DbMaster.Core.Storage;

namespace DbMaster.Wpf.ViewModels;

/// <summary>Non-relation objects (functions, sequences, types, schemas, roles, extensions...): DDL plus details.</summary>
public partial class ObjectDocumentViewModel : DocumentViewModel
{
    public DbTarget Target { get; }
    public DbObject Object { get; }
    [ObservableProperty] private string _ddl = "";
    [ObservableProperty] private string? _error;
    [ObservableProperty] private bool _isEditable;
    [ObservableProperty] private string _kindLabel = "";
    public ObservableCollection<InfoTable> Tables { get; } = new();
    [ObservableProperty] private InfoTable? _selectedTable;

    public override Brush? AccentBrush => ColorOf(Target.Profile);
    public override string? ConnectionId => Target.Profile.Id;
    public override string? StatusText => $"{Target.Profile.Name} · {Target.Database} · {Object.Signature}";

    public ObjectDocumentViewModel(DbTarget target, DbObject obj)
    {
        Target = target;
        Object = obj;
        Title = obj.DisplayName.Length > 40 ? obj.Name : obj.DisplayName;
        Subtitle = $"{target.Profile.Name} · {target.Database}" + (string.IsNullOrEmpty(obj.Schema) ? "" : $" · {obj.Schema}");
        Icon = Icons.For(obj.Kind);
        KindLabel = DbObject.KindSql(obj.Kind).ToLowerInvariant();
        IsEditable = obj.Kind is ObjectKind.Function or ObjectKind.Procedure or ObjectKind.TriggerFunction or ObjectKind.WindowFunction or ObjectKind.View
            || (obj.Kind == ObjectKind.Trigger && target.Server.ServerVersionNum >= 140000);
    }

    /// <summary>Opens the properties form for an object; returns the object after the edit, or null if cancelled. Set by the forms module.</summary>
    public static Func<MainViewModel, DbTarget, DbObject, Task<DbObject?>>? EditHandler { get; set; }

    public bool CanEditProperties => EditHandler != null && Object.Kind is not (ObjectKind.Extension or ObjectKind.Cast or ObjectKind.Language or ObjectKind.EventTrigger
        or ObjectKind.Publication or ObjectKind.Subscription or ObjectKind.ForeignServer or ObjectKind.ForeignDataWrapper or ObjectKind.Rule or ObjectKind.Policy);

    [RelayCommand]
    private async Task EditPropertiesAsync()
    {
        if (EditHandler == null) return;
        var updated = await EditHandler(Main, Target, Object);
        if (updated == null) return;
        if (updated.Name == Object.Name && updated.Schema == Object.Schema) { await LoadAsync(); return; }
        // renamed or moved: reopen under the new name
        var target = Object.Kind == ObjectKind.Database && Target.Database == Object.Name ? Target with { Database = updated.Name } : Target;
        var main = Main;
        await main.CloseDocumentAsync(this);
        await main.OpenObjectAsync(target, updated);
    }

    /// <summary>Set by the view: returns the editor's current text.</summary>
    public Func<string>? EditorText { get; set; }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        var sql = EditorText?.Invoke() ?? Ddl;
        if (Object.Kind == ObjectKind.Trigger) sql = System.Text.RegularExpressions.Regex.Replace(sql, @"^\s*CREATE\s+TRIGGER", "CREATE OR REPLACE TRIGGER", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (Target.Profile.IsProduction && !await Dialogs.ConfirmAsync("Production", "Apply this definition on a PRODUCTION connection?", "Apply", danger: true)) return;
        IsBusy = true;
        Error = null;
        var r = await DbMaster.Core.Ddl.DdlExecutor.ExecuteAsync(Target.Server, Target.Database, sql);
        IsBusy = false;
        if (!r.Success) { Error = r.Error; return; }
        IsDirty = false;
        AppServices.Caches.Invalidate(Target.Server, Target.Database);
        Dialogs.Notify($"{Object.DisplayName} updated", NotifyLevel.Success);
        await LoadAsync();
    }

    [RelayCommand]
    public virtual async Task LoadAsync()
    {
        IsBusy = true;
        Error = null;
        var cat = new CatalogService(Target.Server, Target.Database);
        try
        {
            Ddl = await new DdlGenerator(cat).GenerateAsync(Object);
            Tables.Clear();
            var classOid = CatalogService.CatalogClassOid(Object.Kind);
            if (classOid != 0 && Object.Oid != 0)
            {
                var deps = await cat.ListDependenciesAsync(classOid, Object.Oid);
                Tables.Add(new InfoTable("Dependencies", new[] { "Direction", "Type", "Object", "Dependency" }, deps.Select(d => new string?[] { d.Direction, d.ObjectType, d.Identity, d.DepType })));
            }
            await LoadExtraAsync(cat);
            SelectedTable = Tables.FirstOrDefault();
        }
        catch (Exception ex) { Error = ex.Message; Ddl = "-- " + ex.Message; }
        finally { IsBusy = false; }
    }

    protected virtual async Task LoadExtraAsync(CatalogService cat)
    {
        if (Object.Kind == ObjectKind.Sequence)
        {
            var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, "select last_value::text, is_called::text from " + Object.QualifiedName, r => new string?[] { r.S(0), r.S(1) }, default));
            Tables.Add(new InfoTable("State", new[] { "Last value", "Is called" }, rows));
        }
        else if (Object.Kind == ObjectKind.Role)
        {
            var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, @"
select 'member of', g.rolname, m.admin_option::text from pg_auth_members m join pg_roles g on g.oid = m.roleid join pg_roles u on u.oid = m.member where u.rolname = $1
union all
select 'has member', u.rolname, m.admin_option::text from pg_auth_members m join pg_roles g on g.oid = m.roleid join pg_roles u on u.oid = m.member where g.rolname = $1 order by 1, 2",
                r => new string?[] { r.S(0), r.S(1), r.S(2) }, default, Object.Name));
            Tables.Add(new InfoTable("Membership", new[] { "Relation", "Role", "Admin option" }, rows));
        }
        else if (Object.Kind == ObjectKind.Schema)
        {
            var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, @"
select case c.relkind when 'r' then 'table' when 'p' then 'partitioned table' when 'v' then 'view' when 'm' then 'materialized view' when 'f' then 'foreign table' when 'S' then 'sequence' when 'i' then 'index' else c.relkind::text end,
       count(*)::text, pg_size_pretty(sum(pg_total_relation_size(c.oid)) filter (where c.relkind in ('r','m','p')))
from pg_class c join pg_namespace n on n.oid = c.relnamespace where n.nspname = $1 group by 1 order by 1",
                r => new string?[] { r.S(0), r.S(1), r.Str(2) }, default, Object.Name));
            Tables.Add(new InfoTable("Contents", new[] { "Kind", "Count", "Size" }, rows, "Count"));
        }
        else if (Object.Kind == ObjectKind.Database)
        {
            var rows = await cat.WithConnAsync(c => Db.QueryAsync(c, @"
select 'Size', pg_size_pretty(pg_database_size(current_database()))
union all select 'Encoding', pg_encoding_to_char(encoding) from pg_database where datname = current_database()
union all select 'Collation', datcollate from pg_database where datname = current_database()
union all select 'Connections', count(*)::text from pg_stat_activity where datname = current_database()
union all select 'Transactions committed', xact_commit::text from pg_stat_database where datname = current_database()
union all select 'Transactions rolled back', xact_rollback::text from pg_stat_database where datname = current_database()
union all select 'Cache hit ratio', round(100.0 * blks_hit / nullif(blks_hit + blks_read, 0), 2)::text || ' %' from pg_stat_database where datname = current_database()
union all select 'Deadlocks', deadlocks::text from pg_stat_database where datname = current_database()
union all select 'Temp files', temp_files::text || ' (' || pg_size_pretty(temp_bytes) || ')' from pg_stat_database where datname = current_database()",
                r => new string?[] { r.S(0), r.Str(1) }, default));
            Tables.Add(new InfoTable("Overview", new[] { "Property", "Value" }, rows));
        }
    }

    [RelayCommand]
    private void OpenInEditor() => Main.OpenQuery(Target.Profile, Target.Database, Ddl);

    [RelayCommand]
    private async Task CopyDdlAsync() => await Dialogs.CopyTextAsync(Ddl);

    public override SavedTab? ToSavedTab() => null;
}
