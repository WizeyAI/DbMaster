// STUB: temporary until the grid port (with the real ValueHelperPanel) is merged; delete this file then.
using System.Windows.Controls;

namespace DbMaster.Wpf.Controls.Data;

public sealed class ValueHelperPanel : Border
{
    public enum HelperKind { None, Temporal, UnixInteger, Boolean, Uuid, Json }
    public event Action<string?>? Applied;
    public HelperKind Kind { get; }
    public ValueHelperPanel(GridColumn column, string? current, bool canApply = true, bool showNull = true, bool framed = true) { }
    public void FocusUnix() { }
    private void Unused() => Applied?.Invoke(null);
}
