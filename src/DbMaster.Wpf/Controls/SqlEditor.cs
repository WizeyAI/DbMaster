// STUB: replaced by the AvalonEdit-based SQL editor.
namespace DbMaster.Wpf.Controls;
public sealed class SqlEditor : System.Windows.Controls.UserControl
{
    public string Text { get; set; } = "";
    public bool IsReadOnly { get; set; }
    public event EventHandler? RunStatementRequested;
    public event EventHandler? RunAllRequested;
    public event EventHandler? TextChanged;
    public static void Prewarm() { }
    private void Unused() { RunStatementRequested?.Invoke(this, EventArgs.Empty); RunAllRequested?.Invoke(this, EventArgs.Empty); TextChanged?.Invoke(this, EventArgs.Empty); }
}
