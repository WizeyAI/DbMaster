// STUB: replaced by the WPF port of the cell viewer.
using DbMaster.Wpf.Controls.Data;

namespace DbMaster.Wpf.Views;

public static class CellViewer
{
    public static Task<(bool changed, string? value)> Show(GridColumn col, string? value, bool editable) => Task.FromResult((false, value));
}
