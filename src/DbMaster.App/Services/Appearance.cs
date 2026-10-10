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
        ("Theme default", ""), ("Blue", "#3B82F6"), ("Teal", "#14B8A6"), ("Green", "#22A06B"), ("Violet", "#8B5CF6"),
        ("Pink", "#E5609B"), ("Orange", "#EA7A2E"), ("Red", "#E5484D"), ("Slate", "#64748B"),
    };

    private static bool _hooked;
    private static readonly string[] Keys = { "AccentColor", "AccentSoftColor", "SelectionColor", "SelectionBorderColor" };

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
        if (!_hooked) { app.ActualThemeVariantChanged += (_, _) => ApplyAccent(); _hooked = true; }
        ApplyAccent();
    }

    private static void ApplyAccent()
    {
        var app = Application.Current!;
        var hex = AppServices.Settings.AccentColor;
        if (string.IsNullOrWhiteSpace(hex) || !Color.TryParse(hex, out var accent))
        {
            foreach (var k in Keys) app.Resources.Remove(k);
            return;
        }
        var dark = app.ActualThemeVariant == ThemeVariant.Dark;
        var bg = dark ? Color.Parse("#16181D") : Colors.White;
        app.Resources["AccentColor"] = accent;
        app.Resources["SelectionBorderColor"] = accent;
        app.Resources["AccentSoftColor"] = Mix(bg, accent, dark ? 0.28 : 0.13);
        app.Resources["SelectionColor"] = Mix(bg, accent, dark ? 0.36 : 0.2);
    }

    private static Color Mix(Color a, Color b, double t) =>
        Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
}
