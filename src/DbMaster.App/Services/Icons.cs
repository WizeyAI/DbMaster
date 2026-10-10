using Avalonia.Media;
using DbMaster.Core.Catalog;
using Material.Icons;

namespace DbMaster.App.Services;

public static class Icons
{
    public static MaterialIconKind For(ObjectKind k) => k switch
    {
        ObjectKind.Server => MaterialIconKind.ServerNetwork,
        ObjectKind.Database => MaterialIconKind.Database,
        ObjectKind.Schema => MaterialIconKind.FolderTable,
        ObjectKind.Table => MaterialIconKind.TableLarge,
        ObjectKind.PartitionedTable => MaterialIconKind.Layers,
        ObjectKind.View => MaterialIconKind.TableEye,
        ObjectKind.MaterializedView => MaterialIconKind.TableRefresh,
        ObjectKind.ForeignTable => MaterialIconKind.TableArrowRight,
        ObjectKind.Sequence => MaterialIconKind.FormatListNumbered,
        ObjectKind.Function or ObjectKind.WindowFunction => MaterialIconKind.FunctionVariant,
        ObjectKind.Procedure => MaterialIconKind.CodeBraces,
        ObjectKind.Aggregate => MaterialIconKind.Sigma,
        ObjectKind.TriggerFunction => MaterialIconKind.LightningBolt,
        ObjectKind.Type or ObjectKind.Composite or ObjectKind.Range => MaterialIconKind.Shape,
        ObjectKind.Enum => MaterialIconKind.FormatListBulleted,
        ObjectKind.Domain => MaterialIconKind.CheckCircle,
        ObjectKind.Extension => MaterialIconKind.PuzzleOutline,
        ObjectKind.Role => MaterialIconKind.AccountKey,
        ObjectKind.Tablespace => MaterialIconKind.Harddisk,
        ObjectKind.Column => MaterialIconKind.TableColumn,
        ObjectKind.Index => MaterialIconKind.SortAscending,
        ObjectKind.Constraint => MaterialIconKind.KeyLink,
        ObjectKind.Trigger => MaterialIconKind.LightningBolt,
        ObjectKind.Policy => MaterialIconKind.ShieldLock,
        ObjectKind.Rule => MaterialIconKind.CallSplit,
        ObjectKind.EventTrigger => MaterialIconKind.Bell,
        ObjectKind.Publication => MaterialIconKind.Upload,
        ObjectKind.Subscription => MaterialIconKind.Download,
        ObjectKind.ForeignServer => MaterialIconKind.Lan,
        ObjectKind.ForeignDataWrapper => MaterialIconKind.Web,
        ObjectKind.Collation => MaterialIconKind.FormatLetterCase,
        ObjectKind.Language => MaterialIconKind.Translate,
        ObjectKind.Cast => MaterialIconKind.SwapHorizontal,
        _ => MaterialIconKind.CheckboxBlankOutline,
    };

    public static IBrush Tint(ObjectKind k) => k switch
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

    private static readonly Dictionary<string, IBrush> _cache = new();
    public static IBrush Brush(string hex)
    {
        if (!_cache.TryGetValue(hex, out var b)) _cache[hex] = b = new SolidColorBrush(Color.Parse(hex)).ToImmutable();
        return b;
    }
}
