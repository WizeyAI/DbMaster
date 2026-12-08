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

    // the icon palette: mid tones that read on both the light and the dark theme
    private const string Blue = "#4F8CFF", Cyan = "#3FA7D6", Teal = "#2BB5A6", Green = "#2BB673", Amber = "#E0A526", Orange = "#E07A5F",
        Red = "#E5484D", Violet = "#8B7CF6", Purple = "#C77DFF", Pink = "#D6409F", Slate = "#8A93A3", SteelBlue = "#6B8BC9";

    /// <summary>
    /// The colour an icon takes when nothing else sets it: actions, objects and places each have a hue (connect
    /// is green, run is green, stop and delete are red, tables are cyan, functions are orange…). Null means the icon
    /// keeps the text colour around it: chevrons, close buttons, checkmarks and other purely structural glyphs.
    /// </summary>
    public static Brush? TintFor(IconKind k) => Tints.TryGetValue(k, out var hex) ? Brush(hex) : null;

    private static readonly Dictionary<IconKind, string> Tints = new()
    {
        // connections, servers, databases
        [IconKind.PowerPlug] = Green, [IconKind.LanConnect] = Green, [IconKind.PowerPlugOff] = Red,
        [IconKind.ServerNetwork] = Blue, [IconKind.ServerPlus] = Blue, [IconKind.Database] = Blue, [IconKind.DatabasePlus] = Blue,
        [IconKind.DatabaseArrowRight] = Blue, [IconKind.DatabaseSync] = Blue, [IconKind.DatabaseRemove] = Red,
        [IconKind.DatabaseImport] = Teal, [IconKind.DatabaseExport] = Teal, [IconKind.Lan] = SteelBlue, [IconKind.Web] = SteelBlue,
        // schema objects
        [IconKind.FolderTable] = Amber, [IconKind.FolderOpen] = Amber, [IconKind.FolderOpenOutline] = Amber, [IconKind.FolderPlus] = Amber, [IconKind.FolderMove] = Amber,
        [IconKind.Table] = Cyan, [IconKind.TableLarge] = Cyan, [IconKind.TableArrowRight] = Cyan, [IconKind.TablePlus] = Green, [IconKind.TableMinus] = Red,
        [IconKind.TableEdit] = Amber, [IconKind.TableEye] = Violet, [IconKind.TableRefresh] = Violet, [IconKind.TableColumn] = Violet,
        [IconKind.TableColumnPlusAfter] = Green, [IconKind.TableColumnRemove] = Red, [IconKind.Layers] = Cyan, [IconKind.LayersPlus] = Cyan,
        [IconKind.FunctionVariant] = Orange, [IconKind.CodeBraces] = Orange, [IconKind.Sigma] = Orange, [IconKind.LightningBolt] = Amber,
        [IconKind.FormatListNumbered] = Green, [IconKind.FormatListBulleted] = Amber, [IconKind.Shape] = Amber, [IconKind.CheckCircle] = Green,
        [IconKind.Key] = Amber, [IconKind.KeyVariant] = Amber, [IconKind.KeyLink] = Amber, [IconKind.SortAscending] = Green,
        [IconKind.ShieldLock] = Teal, [IconKind.ShieldAccount] = Purple, [IconKind.ShieldCheckOutline] = Teal, [IconKind.ShieldPlus] = Teal,
        [IconKind.AccountKey] = Purple, [IconKind.AccountMultiple] = Purple, [IconKind.AccountGroup] = Purple, [IconKind.AccountPlus] = Purple,
        [IconKind.AccountEdit] = Purple, [IconKind.AccountRemove] = Red, [IconKind.AccountSwitch] = Purple,
        [IconKind.Harddisk] = Slate, [IconKind.PuzzleOutline] = Teal, [IconKind.PuzzlePlus] = Teal, [IconKind.Bell] = Amber, [IconKind.BellRingOutline] = Amber,
        [IconKind.Upload] = Teal, [IconKind.Download] = Teal, [IconKind.Translate] = SteelBlue, [IconKind.SwapHorizontal] = SteelBlue, [IconKind.SwapVertical] = SteelBlue,
        [IconKind.CallSplit] = Teal, [IconKind.FormatLetterCase] = SteelBlue, [IconKind.VectorLink] = Teal, [IconKind.LinkVariant] = Teal, [IconKind.LinkVariantPlus] = Green, [IconKind.LinkVariantOff] = Red,
        // editor and queries
        [IconKind.CodeTags] = Blue, [IconKind.CodeJson] = Blue, [IconKind.Play] = Green, [IconKind.PlaySpeed] = Green, [IconKind.StopCircleOutline] = Red,
        [IconKind.ChartTimelineVariant] = Violet, [IconKind.ChartBar] = Violet, [IconKind.Graph] = Violet, [IconKind.MonitorDashboard] = Violet, [IconKind.Speedometer] = Violet, [IconKind.Pulse] = Violet,
        [IconKind.SourceCommit] = Teal, [IconKind.SourceBranch] = Teal, [IconKind.Check] = Green, [IconKind.CheckAll] = Green, [IconKind.Undo] = Amber, [IconKind.Restore] = Amber,
        [IconKind.FormatAlignLeft] = SteelBlue, [IconKind.CommentOutline] = SteelBlue, [IconKind.MessageTextOutline] = SteelBlue,
        [IconKind.ContentSave] = Blue, [IconKind.ContentSaveOutline] = Blue, [IconKind.History] = Violet, [IconKind.ProgressClock] = Violet, [IconKind.CalendarRange] = Violet,
        [IconKind.FileDocumentOutline] = SteelBlue, [IconKind.FileDocumentEditOutline] = SteelBlue, [IconKind.FileExportOutline] = Teal, [IconKind.FileImportOutline] = Teal,
        [IconKind.FileCabinet] = Amber, [IconKind.FileTree] = Amber, [IconKind.Export] = Teal, [IconKind.Backup] = Teal, [IconKind.BackupRestore] = Amber,
        [IconKind.Heart] = Red, [IconKind.HeartOutline] = Slate, [IconKind.Creation] = Pink, [IconKind.AutoFix] = Pink, [IconKind.Counter] = SteelBlue,
        // editing, forms, tools
        [IconKind.Pencil] = Amber, [IconKind.PencilOutline] = Amber, [IconKind.RenameBox] = Amber, [IconKind.Plus] = Green, [IconKind.ContentDuplicate] = SteelBlue,
        [IconKind.ContentCopy] = SteelBlue, [IconKind.DeleteOutline] = Red, [IconKind.DeleteSweepOutline] = Red, [IconKind.Broom] = Teal, [IconKind.Eraser] = Amber,
        [IconKind.Refresh] = Teal, [IconKind.Sync] = Teal, [IconKind.Update] = Teal, [IconKind.Send] = Blue, [IconKind.EarHearing] = Violet,
        [IconKind.CompareHorizontal] = Violet, [IconKind.SetMerge] = Green, [IconKind.Tools] = SteelBlue, [IconKind.Toolbox] = SteelBlue,
        [IconKind.Cog] = Slate, [IconKind.CogOutline] = Slate, [IconKind.Keyboard] = Slate, [IconKind.Palette] = Pink, [IconKind.ThemeLightDark] = Slate,
        [IconKind.FilterOutline] = SteelBlue, [IconKind.FilterPlusOutline] = Green, [IconKind.FilterRemoveOutline] = Red,
        [IconKind.Image] = Violet, [IconKind.Svg] = Violet, [IconKind.Tag] = Amber, [IconKind.Tab] = SteelBlue, [IconKind.LockOutline] = Amber,
        [IconKind.MagnifyPlusOutline] = SteelBlue, [IconKind.MagnifyMinusOutline] = SteelBlue, [IconKind.FitToScreenOutline] = SteelBlue,
        // state
        [IconKind.AlertCircle] = Red, [IconKind.AlertCircleOutline] = Amber, [IconKind.AlertOutline] = Amber, [IconKind.CloseCircle] = Red,
        [IconKind.InformationOutline] = Blue, [IconKind.HelpCircleOutline] = Blue, [IconKind.LightbulbOnOutline] = Amber, [IconKind.TimerSand] = Slate,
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
