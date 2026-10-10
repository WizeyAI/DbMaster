using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace DbMaster.App.Services;

/// <summary>Applies theme and accent colour. The accent overrides the theme tokens at application level, with
/// soft and selection tints derived per theme so text stays readable in both.</summary>
public static class Appearance
{
    public static IReadOnlyList<(string Name, string Hex)> Accents { get; } = new[]
    {
        ("Windows accent", ""), ("Blue", "#0078D4"), ("Teal", "#038387"), ("Green", "#107C10"), ("Violet", "#8764B8"),
        ("Pink", "#E3008C"), ("Orange", "#CA5010"), ("Red", "#D13438"), ("Slate", "#69797E"),
    };

    private static bool _hooked;

    public static void Apply()
    {
        var app = Application.Current;
        if (app == null) return;
        app.RequestedThemeVariant = AppServices.Settings.Theme switch
        {
            Core.Settings.ThemeMode.Light => ThemeVariant.Light,
            Core.Settings.ThemeMode.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
        if (!_hooked)
        {
            app.ActualThemeVariantChanged += (_, _) => ApplyAccent();
            if (app.PlatformSettings != null) app.PlatformSettings.ColorValuesChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(ApplyAccent);
            _hooked = true;
        }
        ApplyAccent();
    }

    /// <summary>The Windows accent colour (Settings › Personalization › Colors), or Windows' default blue.</summary>
    public static Color SystemAccent =>
        Application.Current?.PlatformSettings?.GetColorValues().AccentColor1 is { A: > 0 } c ? c : Color.Parse("#0078D4");

    private static void ApplyAccent()
    {
        var app = Application.Current!;
        var hex = AppServices.Settings.AccentColor;
        Color? custom = !string.IsNullOrWhiteSpace(hex) && Color.TryParse(hex, out var c) ? c : null;
        if (app.Styles.OfType<FluentAvalonia.Styling.FluentAvaloniaTheme>().FirstOrDefault() is { } fa)
            fa.CustomAccentColor = custom;
        var dark = app.ActualThemeVariant == ThemeVariant.Dark;
        // Windows uses a lighter shade of the accent on dark backgrounds and a darker one on light backgrounds
        var accent = Shade(custom ?? SystemAccent, dark ? 0.45 : -0.2);
        var bg = dark ? Color.Parse("#272727") : Color.Parse("#FBFBFB");
        app.Resources["AccentColor"] = accent;
        app.Resources["SelectionBorderColor"] = accent;
        app.Resources["AccentSoftColor"] = Mix(bg, accent, dark ? 0.22 : 0.14);
        app.Resources["SelectionColor"] = Mix(bg, accent, dark ? 0.3 : 0.2);
    }

    /// <summary>Positive lightens towards white, negative darkens towards black.</summary>
    private static Color Shade(Color c, double t) => t >= 0 ? Mix(c, Colors.White, t) : Mix(c, Colors.Black, -t);

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
