using System.Windows;
using System.Windows.Media;
using FluentIcons.Common;
using FluentIcons.Wpf;
using DbMaster.Wpf.Services;

namespace DbMaster.Wpf.Controls;

/// <summary>
/// An icon from Microsoft's Fluent System Icons (the set Windows 11 uses), drawn from the bundled icon font. Width sets
/// the glyph size. The colour is the icon's own tint (<see cref="Icons.TintFor"/>: green for run and connect, cyan for
/// tables, orange for functions…) unless Foreground is set explicitly or <see cref="Tinted"/> is turned off, in which
/// case it follows the text colour around it.
/// </summary>
public class AppIcon : FluentIcon
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(IconKind), typeof(AppIcon),
        new PropertyMetadata(default(IconKind), (d, _) => ((AppIcon)d).OnKindChanged()));

    public static readonly DependencyProperty TintedProperty = DependencyProperty.Register(nameof(Tinted), typeof(bool), typeof(AppIcon),
        new PropertyMetadata(true, (d, _) => ((AppIcon)d).OnKindChanged()));

    /// <summary>False keeps the icon in the surrounding text colour (toolbars that should stay quiet, accent buttons).</summary>
    public bool Tinted
    {
        get => (bool)GetValue(TintedProperty);
        set => SetValue(TintedProperty, value);
    }

    public IconKind Kind
    {
        get => (IconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    private Brush? _tintApplied;

    private void OnKindChanged()
    {
        Icon = Map(Kind);
        // only a colour this class put there is replaced; an explicit Foreground (local value, binding, resource) wins
        var local = ReadLocalValue(ForegroundProperty);
        bool ours = local == DependencyProperty.UnsetValue || (_tintApplied != null && ReferenceEquals(local, _tintApplied));
        if (!ours) return;
        var tint = Tinted ? Icons.TintFor(Kind) : null;
        if (tint != null) { SetValue(ForegroundProperty, tint); _tintApplied = tint; }
        else if (_tintApplied != null) { ClearValue(ForegroundProperty); _tintApplied = null; }
    }

    static AppIcon()
    {
        WidthProperty.OverrideMetadata(typeof(AppIcon), new FrameworkPropertyMetadata(16.0, (d, e) => { if (e.NewValue is double w && w > 0 && !double.IsNaN(w)) ((AppIcon)d).FontSize = w; }));
        HeightProperty.OverrideMetadata(typeof(AppIcon), new FrameworkPropertyMetadata(16.0));
    }

    public AppIcon()
    {
        FontSize = 16;
        IconVariant = IconVariant.Regular;
        OnKindChanged();
    }

    public static Icon Map(IconKind kind) => Fluent.TryGetValue(kind, out var icon) ? icon : FluentIcons.Common.Icon.Circle;

    private static readonly Dictionary<IconKind, Icon> Fluent = new()
    {
        [IconKind.AccountEdit] = Icon.PersonEdit,
        [IconKind.AccountGroup] = Icon.PeopleTeam,
        [IconKind.AccountKey] = Icon.PersonKey,
        [IconKind.AccountMultiple] = Icon.People,
        [IconKind.AccountPlus] = Icon.PersonAdd,
        [IconKind.AccountRemove] = Icon.PersonDelete,
        [IconKind.AccountSwitch] = Icon.PersonSwap,
        [IconKind.AlertCircle] = Icon.ErrorCircle,
        [IconKind.AlertCircleOutline] = Icon.ErrorCircle,
        [IconKind.AlertOutline] = Icon.Warning,
        [IconKind.ArrowDown] = Icon.ArrowDown,
        [IconKind.ArrowLeftRight] = Icon.ArrowSwap,
        [IconKind.ArrowUp] = Icon.ArrowUp,
        [IconKind.AutoFix] = Icon.Wand,
        [IconKind.Backup] = Icon.CloudArrowUp,
        [IconKind.BackupRestore] = Icon.ArrowCounterclockwise,
        [IconKind.Bell] = Icon.Alert,
        [IconKind.BellRingOutline] = Icon.AlertOn,
        [IconKind.Broom] = Icon.Broom,
        [IconKind.CalendarRange] = Icon.CalendarMonth,
        [IconKind.CallSplit] = Icon.ArrowSplit,
        [IconKind.ChartBar] = Icon.DataBarVertical,
        [IconKind.ChartTimelineVariant] = Icon.DataLine,
        [IconKind.Check] = Icon.Checkmark,
        [IconKind.CheckAll] = Icon.CheckmarkCircle,
        [IconKind.CheckCircle] = Icon.CheckmarkCircle,
        [IconKind.CheckboxBlankOutline] = Icon.CheckboxUnchecked,
        [IconKind.ChevronDown] = Icon.ChevronDown,
        [IconKind.ChevronLeft] = Icon.ChevronLeft,
        [IconKind.ChevronRight] = Icon.ChevronRight,
        [IconKind.Circle] = Icon.Circle,
        [IconKind.Close] = Icon.Dismiss,
        [IconKind.CloseCircle] = Icon.DismissCircle,
        [IconKind.CodeBraces] = Icon.BracesVariable,
        [IconKind.CodeJson] = Icon.Braces,
        [IconKind.CodeTags] = Icon.Code,
        [IconKind.Cog] = Icon.Settings,
        [IconKind.CogOutline] = Icon.Settings,
        [IconKind.CommentOutline] = Icon.Comment,
        [IconKind.CompareHorizontal] = Icon.SplitVertical,
        [IconKind.ContentCopy] = Icon.Copy,
        [IconKind.ContentDuplicate] = Icon.DocumentCopy,
        [IconKind.ContentSave] = Icon.Save,
        [IconKind.ContentSaveOutline] = Icon.Save,
        [IconKind.Counter] = Icon.NumberSymbol,
        [IconKind.Creation] = Icon.Sparkle,
        [IconKind.Database] = Icon.Database,
        [IconKind.DatabaseArrowRight] = Icon.DatabaseArrowRight,
        [IconKind.DatabaseExport] = Icon.DatabaseArrowUp,
        [IconKind.DatabaseImport] = Icon.DatabaseArrowDown,
        [IconKind.DatabasePlus] = Icon.DatabasePlugConnected,
        [IconKind.DatabaseRemove] = Icon.DatabaseWarning,
        [IconKind.DatabaseSync] = Icon.DatabaseSwitch,
        [IconKind.DeleteOutline] = Icon.Delete,
        [IconKind.DeleteSweepOutline] = Icon.DeleteDismiss,
        [IconKind.Download] = Icon.ArrowDownload,
        [IconKind.EarHearing] = Icon.Accessibility,
        [IconKind.Eraser] = Icon.Eraser,
        [IconKind.Export] = Icon.ShareAndroid,
        [IconKind.FileCabinet] = Icon.Archive,
        [IconKind.FileDocumentEditOutline] = Icon.DocumentEdit,
        [IconKind.FileDocumentOutline] = Icon.Document,
        [IconKind.FileExportOutline] = Icon.DocumentArrowUp,
        [IconKind.FileImportOutline] = Icon.DocumentArrowDown,
        [IconKind.FileTree] = Icon.TextBulletListTree,
        [IconKind.FilterOutline] = Icon.Filter,
        [IconKind.FilterPlusOutline] = Icon.FilterAdd,
        [IconKind.FilterRemoveOutline] = Icon.FilterDismiss,
        [IconKind.FitToScreenOutline] = Icon.ScaleFit,
        [IconKind.FocusFieldHorizontal] = Icon.ArrowBidirectionalLeftRight,
        [IconKind.FolderMove] = Icon.FolderArrowRight,
        [IconKind.FolderOpen] = Icon.FolderOpen,
        [IconKind.FolderOpenOutline] = Icon.FolderOpen,
        [IconKind.FolderPlus] = Icon.FolderAdd,
        [IconKind.FolderTable] = Icon.Folder,
        [IconKind.FormatAlignLeft] = Icon.TextAlignLeft,
        [IconKind.FormatLetterCase] = Icon.TextCaseTitle,
        [IconKind.FormatListBulleted] = Icon.TextBulletList,
        [IconKind.FormatListNumbered] = Icon.TextNumberList,
        [IconKind.FunctionVariant] = Icon.MathFormula,
        [IconKind.Graph] = Icon.Flowchart,
        [IconKind.Harddisk] = Icon.HardDrive,
        [IconKind.Heart] = Icon.Heart,
        [IconKind.HeartOutline] = Icon.Heart,
        [IconKind.HelpCircleOutline] = Icon.QuestionCircle,
        [IconKind.History] = Icon.History,
        [IconKind.Image] = Icon.Image,
        [IconKind.InformationOutline] = Icon.Info,
        [IconKind.Key] = Icon.Key,
        [IconKind.KeyLink] = Icon.KeyMultiple,
        [IconKind.KeyVariant] = Icon.Key,
        [IconKind.Keyboard] = Icon.Keyboard,
        [IconKind.Lan] = Icon.Organization,
        [IconKind.LanConnect] = Icon.PlugConnected,
        [IconKind.Layers] = Icon.Layer,
        [IconKind.LayersPlus] = Icon.LayerDiagonalAdd,
        [IconKind.LightbulbOnOutline] = Icon.Lightbulb,
        [IconKind.LightningBolt] = Icon.Flash,
        [IconKind.LinkVariant] = Icon.Link,
        [IconKind.LinkVariantOff] = Icon.LinkDismiss,
        [IconKind.LinkVariantPlus] = Icon.LinkAdd,
        [IconKind.LockOutline] = Icon.LockClosed,
        [IconKind.Magnify] = Icon.Search,
        [IconKind.MagnifyMinusOutline] = Icon.ZoomOut,
        [IconKind.MagnifyPlusOutline] = Icon.ZoomIn,
        [IconKind.MessageTextOutline] = Icon.Chat,
        [IconKind.MonitorDashboard] = Icon.DataArea,
        [IconKind.OpenInNew] = Icon.Open,
        [IconKind.PageFirst] = Icon.ArrowPrevious,
        [IconKind.Palette] = Icon.Color,
        [IconKind.Pause] = Icon.Pause,
        [IconKind.Pencil] = Icon.Edit,
        [IconKind.PencilOutline] = Icon.Edit,
        [IconKind.Pin] = Icon.Pin,
        [IconKind.Play] = Icon.Play,
        [IconKind.PlaySpeed] = Icon.TopSpeed,
        [IconKind.Plus] = Icon.Add,
        [IconKind.PowerPlug] = Icon.PlugConnected,
        [IconKind.PowerPlugOff] = Icon.PlugDisconnected,
        [IconKind.ProgressClock] = Icon.Clock,
        [IconKind.Pulse] = Icon.Pulse,
        [IconKind.PuzzleOutline] = Icon.PuzzlePiece,
        [IconKind.PuzzlePlus] = Icon.PuzzlePieceShield,
        [IconKind.Refresh] = Icon.ArrowClockwise,
        [IconKind.RenameBox] = Icon.Rename,
        [IconKind.Restore] = Icon.ArrowReset,
        [IconKind.Send] = Icon.Send,
        [IconKind.ServerNetwork] = Icon.Server,
        [IconKind.ServerPlus] = Icon.ServerPlay,
        [IconKind.SetMerge] = Icon.Merge,
        [IconKind.Shape] = Icon.Shapes,
        [IconKind.ShieldAccount] = Icon.ShieldPerson,
        [IconKind.ShieldCheckOutline] = Icon.ShieldCheckmark,
        [IconKind.ShieldLock] = Icon.ShieldLock,
        [IconKind.ShieldPlus] = Icon.ShieldAdd,
        [IconKind.Sigma] = Icon.MathSymbols,
        [IconKind.SortAscending] = Icon.ArrowSortUp,
        [IconKind.SourceBranch] = Icon.Branch,
        [IconKind.SourceCommit] = Icon.BranchFork,
        [IconKind.Speedometer] = Icon.Gauge,
        [IconKind.StopCircleOutline] = Icon.RecordStop,
        [IconKind.Svg] = Icon.ImageArrowForward,
        [IconKind.SwapHorizontal] = Icon.ArrowSwap,
        [IconKind.SwapVertical] = Icon.ArrowSortDownLines,
        [IconKind.Sync] = Icon.ArrowSync,
        [IconKind.Tab] = Icon.Tab,
        [IconKind.Table] = Icon.Table,
        [IconKind.TableArrowRight] = Icon.TableArrowUp,
        [IconKind.TableColumn] = Icon.TableSimple,
        [IconKind.TableColumnPlusAfter] = Icon.TableInsertColumn,
        [IconKind.TableColumnRemove] = Icon.TableDeleteColumn,
        [IconKind.TableEdit] = Icon.TableEdit,
        [IconKind.TableEye] = Icon.TableSearch,
        [IconKind.TableLarge] = Icon.Table,
        [IconKind.TableMinus] = Icon.TableDeleteRow,
        [IconKind.TablePlus] = Icon.TableAdd,
        [IconKind.TableRefresh] = Icon.TableLightning,
        [IconKind.Tag] = Icon.Tag,
        [IconKind.ThemeLightDark] = Icon.DarkTheme,
        [IconKind.TimerSand] = Icon.HourglassHalf,
        [IconKind.Toolbox] = Icon.Toolbox,
        [IconKind.Tools] = Icon.Wrench,
        [IconKind.Translate] = Icon.Translate,
        [IconKind.Undo] = Icon.ArrowUndo,
        [IconKind.Update] = Icon.ArrowUp,
        [IconKind.Upload] = Icon.ArrowUpload,
        [IconKind.VectorLink] = Icon.BranchFork,
        [IconKind.ViewAgendaOutline] = Icon.RectangleLandscape,
        [IconKind.ViewList] = Icon.List,
        [IconKind.ViewSplitHorizontal] = Icon.SplitHorizontal,
        [IconKind.ViewSplitVertical] = Icon.SplitVertical,
        [IconKind.Web] = Icon.Globe,
    };
}
