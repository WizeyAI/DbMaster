using System.Windows.Media;
using DbMaster.Core.Catalog;

namespace DbMaster.Wpf.Services;

public static class Icons
{
    public static IconKind For(ObjectKind k) => k switch
    {
        ObjectKind.Server => IconKind.ServerNetwork,
        ObjectKind.Database => IconKind.Database,
        ObjectKind.Schema => IconKind.FolderTable,
        ObjectKind.Table => IconKind.TableLarge,
        ObjectKind.PartitionedTable => IconKind.Layers,
        ObjectKind.View => IconKind.TableEye,
        ObjectKind.MaterializedView => IconKind.TableRefresh,
        ObjectKind.ForeignTable => IconKind.TableArrowRight,
        ObjectKind.Sequence => IconKind.FormatListNumbered,
        ObjectKind.Function or ObjectKind.WindowFunction => IconKind.FunctionVariant,
        ObjectKind.Procedure => IconKind.CodeBraces,
        ObjectKind.Aggregate => IconKind.Sigma,
        ObjectKind.TriggerFunction => IconKind.LightningBolt,
        ObjectKind.Type or ObjectKind.Composite or ObjectKind.Range => IconKind.Shape,
        ObjectKind.Enum => IconKind.FormatListBulleted,
        ObjectKind.Domain => IconKind.CheckCircle,
        ObjectKind.Extension => IconKind.PuzzleOutline,
        ObjectKind.Role => IconKind.AccountKey,
        ObjectKind.Tablespace => IconKind.Harddisk,
        ObjectKind.Column => IconKind.TableColumn,
        ObjectKind.Index => IconKind.SortAscending,
        ObjectKind.Constraint => IconKind.KeyLink,
        ObjectKind.Trigger => IconKind.LightningBolt,
        ObjectKind.Policy => IconKind.ShieldLock,
        ObjectKind.Rule => IconKind.CallSplit,
        ObjectKind.EventTrigger => IconKind.Bell,
        ObjectKind.Publication => IconKind.Upload,
        ObjectKind.Subscription => IconKind.Download,
        ObjectKind.ForeignServer => IconKind.Lan,
        ObjectKind.ForeignDataWrapper => IconKind.Web,
        ObjectKind.Collation => IconKind.FormatLetterCase,
        ObjectKind.Language => IconKind.Translate,
        ObjectKind.Cast => IconKind.SwapHorizontal,
        _ => IconKind.CheckboxBlankOutline,
    };

    public static Brush Tint(ObjectKind k) => k switch
    {
        ObjectKind.Database or ObjectKind.Server => Brush("#4F8CFF"),
        ObjectKind.Schema => Brush("#D9A441"),
        ObjectKind.Table or ObjectKind.PartitionedTable => Brush("#3FA7D6"),
        ObjectKind.View or ObjectKind.MaterializedView => Brush("#8B7CF6"),
        ObjectKind.ForeignTable => Brush("#3FA7D6"),
        ObjectKind.Function or ObjectKind.Procedure or ObjectKind.Aggregate or ObjectKind.WindowFunction => Brush("#E07A5F"),
        ObjectKind.TriggerFunction or ObjectKind.Trigger => Brush("#F2B134"),
        ObjectKind.Sequence => Brush("#2BB673"),
        ObjectKind.Index => Brush("#2BB673"),
        ObjectKind.Constraint => Brush("#E5B53A"),
        ObjectKind.Role => Brush("#C77DFF"),
        ObjectKind.Extension => Brush("#4DB6AC"),
        _ => Brush("#8A93A3"),
    };

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Brush> _cache = new();

    /// <summary>A frozen (immutable, usable from any thread) brush for a #RRGGBB or #AARRGGBB colour.</summary>
    public static Brush Brush(string hex) => _cache.GetOrAdd(hex, h =>
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(h));
        b.Freeze();
        return b;
    });
}
