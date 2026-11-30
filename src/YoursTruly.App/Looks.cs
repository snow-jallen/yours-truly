using Avalonia;
using Avalonia.Platform;
using Avalonia.Styling;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App;

/// <summary>Puts the chosen appearance on the whole app. The palettes are in
/// Theme/Palette.axaml; this only says which one is in use, and how big things are.</summary>
public static class Looks
{
    /// <summary>The computer's high-contrast setting, which wins over light or dark.
    /// Built on Dark so anything Fluent draws that the palette does not cover comes out
    /// light-on-black too.</summary>
    public static readonly ThemeVariant HighContrast = new("HighContrast", ThemeVariant.Dark);

    private static Appearance _appearance = Appearance.System;
    private static bool _watching;

    public static void Apply(Appearance appearance)
    {
        _appearance = appearance;
        if (Application.Current is not { } app) return;
        Watch(app);
        app.RequestedThemeVariant = Variant(appearance, WantsHighContrast(app));
    }

    /// <summary>Which palette to use. High contrast is the computer's choice for
    /// everything on it, so it beats this app's own light or dark.</summary>
    public static ThemeVariant Variant(Appearance appearance, bool highContrast) =>
        highContrast
            ? HighContrast
            : appearance switch
            {
                Appearance.Light => ThemeVariant.Light,
                Appearance.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };

    private static bool WantsHighContrast(Application app) =>
        app.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High;

    /// <summary>Turning high contrast on or off while the app is open takes effect
    /// straight away, as it does everywhere else on the computer.</summary>
    private static void Watch(Application app)
    {
        if (_watching || app.PlatformSettings is not { } platform) return;
        _watching = true;
        platform.ColorValuesChanged += (_, _) => Apply(_appearance);
    }

    // --- text size -------------------------------------------------------------------

    /// <summary>How much bigger than normal everything is drawn. The whole window is
    /// scaled rather than each font, so columns, chips and panels with fixed widths
    /// grow with the words in them instead of clipping them.</summary>
    public static double Scale { get; private set; } = 1.0;

    /// <summary>Raised when <see cref="Scale"/> changes; the window listens.</summary>
    public static event Action? ScaleChanged;

    public static double ScaleFor(TextSize size) => size switch
    {
        TextSize.Larger => 1.15,
        TextSize.Largest => 1.3,
        _ => 1.0,
    };

    public static void Apply(TextSize size)
    {
        var scale = ScaleFor(size);
        if (Math.Abs(scale - Scale) < 0.001) return;
        Scale = scale;
        ScaleChanged?.Invoke();
    }
}
