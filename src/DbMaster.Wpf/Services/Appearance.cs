using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using CoreTheme = DbMaster.Core.Settings.ThemeMode;

namespace DbMaster.Wpf.Services;

/// <summary>
/// Theme, accent colour and density. Standard controls use the Windows 11 theme that ships with WPF
/// (Application.ThemeMode); the app's palette (Styles/Light.xaml or Dark.xaml) follows it, the accent is the Windows
/// accent unless the user picked one, and the controls are made denser than the theme's touch-friendly sizes.
/// </summary>
public static class Appearance
{
    public static IReadOnlyList<(string Name, string Hex)> Accents { get; } = new[]
    {
        ("Windows accent", ""), ("Blue", "#0078D4"), ("Teal", "#038387"), ("Green", "#107C10"), ("Violet", "#8764B8"),
        ("Pink", "#E3008C"), ("Orange", "#CA5010"), ("Red", "#D13438"), ("Slate", "#69797E"),
    };

    private static ResourceDictionary? _palette;
    private static bool _hooked;

    /// <summary>True when the dark palette is in use.</summary>
    public static bool IsDark { get; private set; }

    /// <summary>Raised after the palette or accent changed (custom-drawn controls rebuild their brushes).</summary>
    public static event Action? Changed;

    public static void Initialize(Application app)
    {
        Apply();
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/DbMaster;component/Styles/Controls.xaml") });
        if (!_hooked)
        {
            _hooked = true;
            // Windows light/dark or accent changed while running
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
                    app.Dispatcher.BeginInvoke(Apply);
            };
        }
    }

    private static bool _applied;
    private static Color? _accentApplied;

    /// <summary>
    /// Applies the theme setting (follow Windows / light / dark), the accent and the density. Called after every
    /// settings change, so it only touches what changed: swapping the Windows 11 theme, the palette and the density
    /// styles re-templates every control in the app, which must happen when the theme flips and never when an
    /// unrelated setting such as word wrap is toggled.
    /// </summary>
    public static void Apply()
    {
        var app = Application.Current;
        if (app == null) return;
        var mode = AppServices.Settings.Theme;
        bool dark = mode == CoreTheme.Dark || (mode == CoreTheme.System && WindowsUsesDarkApps());
        bool themeChanged = !_applied || dark != IsDark;
        if (themeChanged)
        {
            try { app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light; }
            catch (Exception ex) { App.Log(ex); /* older Windows: classic controls, still usable */ }
            IsDark = dark;

            var palette = new ResourceDictionary { Source = new Uri($"pack://application:,,,/DbMaster;component/Styles/{(dark ? "Dark" : "Light")}.xaml") };
            var merged = app.Resources.MergedDictionaries;
            if (_palette != null) merged.Remove(_palette);
            merged.Add(palette);
            _palette = palette;
            _accentApplied = null; // the palette carries default accent brushes; put ours back on top
        }

        bool accentChanged = ApplyAccent(app, dark);
        // the density styles build on the theme's own, so they are rebuilt when the theme is replaced
        if (themeChanged) ApplyDensity(app);
        _applied = true;
        if (themeChanged || accentChanged) Changed?.Invoke();
    }

    private static bool WindowsUsesDarkApps()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    /// <summary>The Windows accent colour (Settings › Personalization › Colors), or Windows' default blue.</summary>
    public static Color SystemAccent
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (key?.GetValue("AccentColor") is int abgr)
                    return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
            }
            catch { /* fall through */ }
            return Color.FromRgb(0x00, 0x78, 0xD4);
        }
    }

    /// <summary>Puts the accent brushes in the app resources; returns false when they are already in place.</summary>
    private static bool ApplyAccent(Application app, bool dark)
    {
        var hex = AppServices.Settings.AccentColor;
        Color? custom = null;
        if (!string.IsNullOrWhiteSpace(hex)) { try { custom = (Color)ColorConverter.ConvertFromString(hex); } catch { /* ignore a bad value */ } }
        // Windows uses a lighter shade of the accent on dark backgrounds and a darker one on light backgrounds
        var accent = Shade(custom ?? SystemAccent, dark ? 0.45 : -0.2);
        if (_accentApplied == accent) return false;
        _accentApplied = accent;
        var bg = dark ? Color.FromRgb(0x27, 0x27, 0x27) : Color.FromRgb(0xFB, 0xFB, 0xFB);
        var soft = Mix(bg, accent, dark ? 0.22 : 0.14);
        var sel = Mix(bg, accent, dark ? 0.3 : 0.2);
        Set(app, "Accent", accent);
        Set(app, "SelectionBorder", accent);
        Set(app, "AccentSoft", soft);
        Set(app, "Selection", sel);
        return true;
    }

    private static void Set(Application app, string key, Color c)
    {
        app.Resources[key + "Color"] = c;
        var b = new SolidColorBrush(c);
        b.Freeze();
        app.Resources[key] = b;
    }

    /// <summary>
    /// Desktop density. The Windows 11 theme is sized for touch (32px fields and buttons, 14px text); a desktop tool
    /// uses about 24-26px controls and 13px text. Theme keys read through DynamicResource are overridden directly;
    /// the rest gets implicit styles based on the theme's own, so templates and colours stay the theme's.
    /// </summary>
    private static void ApplyDensity(Application app)
    {
        var r = app.Resources;
        r["ControlContentThemeFontSize"] = 13.0;
        r["ContentControlFontSize"] = 13.0;
        r["TextControlThemeMinHeight"] = 26.0;
        r["TextControlThemePadding"] = new Thickness(8, 3, 6, 4);
        r["ComboBoxPadding"] = new Thickness(10, 3, 0, 4);
        r["ComboBoxEditableTextPadding"] = new Thickness(9, 3, 32, 4);
        r["ListBoxItemPadding"] = new Thickness(8, 3, 8, 4);

        Dense(app, typeof(Button), (Control.PaddingProperty, new Thickness(10, 3, 10, 4)), (FrameworkElement.MinHeightProperty, 26.0));
        Dense(app, typeof(ToggleButton), (Control.PaddingProperty, new Thickness(10, 3, 10, 4)), (FrameworkElement.MinHeightProperty, 26.0));
        Dense(app, typeof(RepeatButton), (Control.PaddingProperty, new Thickness(4)));
        Dense(app, typeof(CheckBox), (FrameworkElement.MinHeightProperty, 24.0), (Control.PaddingProperty, new Thickness(6, 2, 0, 0)));
        Dense(app, typeof(RadioButton), (FrameworkElement.MinHeightProperty, 24.0), (Control.PaddingProperty, new Thickness(6, 2, 0, 0)));
        Dense(app, typeof(TextBox), (FrameworkElement.MinHeightProperty, 26.0), (Control.PaddingProperty, new Thickness(8, 3, 6, 4)));
        Dense(app, typeof(PasswordBox), (FrameworkElement.MinHeightProperty, 26.0), (Control.PaddingProperty, new Thickness(8, 3, 6, 4)));
        Dense(app, typeof(ComboBox), (FrameworkElement.MinHeightProperty, 26.0));
        Dense(app, typeof(ComboBoxItem), (Control.PaddingProperty, new Thickness(10, 3, 10, 4)), (FrameworkElement.MinHeightProperty, 0.0));
        Dense(app, typeof(ListBoxItem), (Control.PaddingProperty, new Thickness(8, 3, 8, 4)), (FrameworkElement.MinHeightProperty, 0.0));
        Dense(app, typeof(TabItem), (Control.PaddingProperty, new Thickness(10, 2, 10, 3)), (FrameworkElement.MinHeightProperty, 0.0), (Control.FontSizeProperty, 13.0));
        Dense(app, typeof(Window), (Control.FontSizeProperty, 13.0), (Control.FontFamilyProperty, new FontFamily("Segoe UI Variable Text, Segoe UI")));
    }

    /// <summary>An implicit style for a control type, based on the current theme's style for it.</summary>
    private static void Dense(Application app, Type type, params (DependencyProperty p, object v)[] setters)
    {
        try
        {
            app.Resources.Remove(type);
            var style = new Style(type, app.TryFindResource(type) as Style);
            foreach (var (p, v) in setters) style.Setters.Add(new Setter(p, v));
            app.Resources[type] = style;
        }
        catch (Exception ex) { App.Log(ex); }
    }

    /// <summary>Positive lightens towards white, negative darkens towards black.</summary>
    public static Color Shade(Color c, double t) => t >= 0 ? Mix(c, Colors.White, t) : Mix(c, Colors.Black, -t);

    public static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
