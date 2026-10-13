// STUB: replaced by the WPF port of the Forms module (DDL forms, table designer, import/export).
using System.Windows.Controls;
using DbMaster.Core.Catalog;
using DbMaster.Wpf.ViewModels;

namespace DbMaster.Wpf.Forms;

public static partial class DdlActions
{
    public static void Register() { }
    public static Task<bool> RenameAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => Task.FromResult(false);
    public static Task<bool> DropAsync(MainViewModel main, ExplorerNode node, DbTarget t, DbObject o) => Task.FromResult(false);
}

public static class TransferActions
{
    public static void Register() { }
    public static void OpenTasks(MainViewModel main) { }
    public static Task<bool> ExportAsync(MainViewModel main, DbTarget t, List<DbObject> tables, string? query = null, string? queryName = null) => Task.FromResult(false);
}

public sealed partial class TableDesignerViewModel : DocumentViewModel
{
    public static Task OpenAsync(MainViewModel main, DbTarget t, string schema, DbObject? existing) => Task.CompletedTask;
}

public sealed class TableDesignerView : UserControl { }
