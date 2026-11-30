using System.Globalization;
using System.Text.RegularExpressions;
using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

/// <summary>The colours, measured. Every pair below is one the screens actually draw one
/// on top of the other; the ratios are WCAG's. Words need 4.5 to 1, the edge of
/// something you click needs 3 to 1. The quiet ink used to be 3.1 and the salmon chip
/// 4.2, and nobody noticed by looking — which is the reason this is a test.</summary>
public sealed partial class PaletteTests
{
    private static string Source(params string[] parts) =>
        File.ReadAllText(Path.Combine([TestPaths.RepoRoot!, "src", "YoursTruly.App", .. parts]));

    /// <summary>Theme name → token → colour, read out of Palette.axaml itself, so the
    /// test is about the file that ships and not a copy of it.</summary>
    private static Dictionary<string, Dictionary<string, string>> Themes()
    {
        var palette = Source("Theme", "Palette.axaml");
        var themes = new Dictionary<string, Dictionary<string, string>>();
        foreach (Match theme in ThemeBlock().Matches(palette))
        {
            var key = theme.Groups["key"].Value;
            var name = key.Contains("HighContrast", StringComparison.Ordinal) ? "HighContrast" : key;
            themes[name] = Brush().Matches(theme.Groups["body"].Value)
                .ToDictionary(m => m.Groups["name"].Value, m => m.Groups["colour"].Value);
        }
        return themes;
    }

    /// <summary>Words, and what they are written on.</summary>
    public static readonly (string Ink, string On)[] TextPairs =
    [
        ("Ink", "Ground"), ("Ink", "Surface"), ("Ink", "Surface2"), ("Ink", "Surface3"), ("Ink", "AccentSoft"),
        ("Ink2", "Ground"), ("Ink2", "Surface"), ("Ink2", "Surface2"), ("Ink2", "Surface3"), ("Ink2", "AccentSoft"),
        ("Ink3", "Ground"), ("Ink3", "Surface"), ("Ink3", "Surface2"), ("Ink3", "AccentSoft"),
        ("Ink", "WarnSoft"), ("Ink", "CritSoft"), ("Ink2", "WarnSoft"),
        ("AccentInk", "AccentSoft"), ("AccentInk", "Surface"), ("AccentInk", "Surface2"),
        ("OnAccent", "Accent"), ("OnAccent", "AccentInk"),
        ("Good", "GoodSoft"), ("Good", "Surface"), ("Good", "Surface2"),
        ("Warn", "WarnSoft"), ("Warn", "Surface"), ("Warn", "Surface2"),
        ("Crit", "CritSoft"), ("Crit", "Surface"), ("Crit", "Surface2"),
        ("OnAccent", "ChEmail"), ("OnAccent", "ChText"), ("OnAccent", "ChVoice"),
        ("ChVoice", "ChVoiceSoft"), ("ChVoice", "Surface"),
    ];

    /// <summary>Edges and marks that have to be found but are not words: the outline of
    /// a box to type in, a chip that is on, the bar beside the chosen row.</summary>
    public static readonly (string Mark, string On)[] InterfacePairs =
    [
        ("FieldLine", "Surface"), ("FieldLine", "Ground"), ("FieldLine", "Surface2"),
        ("Accent", "Surface"), ("Accent", "Surface2"), ("Accent", "AccentSoft"),
        ("ChEmail", "Surface"), ("ChText", "Surface"), ("ChVoice", "Surface"),
    ];

    public static TheoryData<string> ThemeNames() => ["Light", "Dark", "HighContrast"];

    [Theory]
    [MemberData(nameof(ThemeNames))]
    public void Words_are_readable_on_whatever_they_sit_on(string theme)
    {
        var colours = Themes()[theme];
        var failures = TextPairs
            .Select(p => (p, ratio: Contrast(colours[p.Ink], colours[p.On])))
            .Where(x => x.ratio < 4.5)
            .Select(x => $"{x.p.Ink} on {x.p.On}: {x.ratio:F2}")
            .ToList();
        Assert.True(failures.Count == 0, $"{theme}: " + string.Join("; ", failures));
    }

    [Theory]
    [MemberData(nameof(ThemeNames))]
    public void Edges_and_marks_can_be_found(string theme)
    {
        var colours = Themes()[theme];
        var failures = InterfacePairs
            .Select(p => (p, ratio: Contrast(colours[p.Mark], colours[p.On])))
            .Where(x => x.ratio < 3)
            .Select(x => $"{x.p.Mark} on {x.p.On}: {x.ratio:F2}")
            .ToList();
        Assert.True(failures.Count == 0, $"{theme}: " + string.Join("; ", failures));
    }

    [Fact]
    public void Every_theme_defines_every_token()
    {
        var themes = Themes();
        var light = themes["Light"].Keys.ToHashSet();
        Assert.All(themes, t => Assert.Equal(light.Order(), t.Value.Keys.Order()));
    }

    /// <summary>Fluent's own accent is the computer's, Windows blue as often as not; the
    /// tick boxes and radio buttons came out in it until each theme named its own.</summary>
    [Fact]
    public void The_tick_boxes_are_in_the_brand_purple_not_the_computers_accent()
    {
        var palette = Source("Theme", "Palette.axaml");
        Assert.Contains("<Color x:Key=\"FluentAccentLight\">#694293</Color>", palette, StringComparison.Ordinal);
        var app = File.ReadAllText(Path.Combine(TestPaths.RepoRoot!, "src", "YoursTruly.App", "App.axaml"));
        foreach (var key in (string[])["FluentAccentLight", "FluentAccentDark"])
            Assert.Contains($"Accent=\"{{StaticResource {key}}}\"", app, StringComparison.Ordinal);
    }

    [Fact]
    public void No_colour_is_written_anywhere_but_the_palette()
    {
        var folder = Path.Combine(TestPaths.RepoRoot!, "src", "YoursTruly.App");
        var offenders = Directory.EnumerateFiles(folder, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith("Palette.axaml", StringComparison.Ordinal))
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, i, line)))
            .Where(x => ColourLiteral().IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();
        Assert.True(offenders.Count == 0, string.Join(Environment.NewLine, offenders));
    }

    /// <summary>Eleven is the floor. These are often older eyes, and the nine-point line
    /// under the logo was the first thing a reviewer could not read.</summary>
    [Fact]
    public void Nothing_is_written_smaller_than_eleven()
    {
        var folder = Path.Combine(TestPaths.RepoRoot!, "src", "YoursTruly.App");
        var small = Directory.EnumerateFiles(folder, "*.axaml", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => (f, i, line)))
            .SelectMany(x => FontSize().Matches(x.line).Select(m => (x.f, x.i, size: double.Parse(m.Groups["size"].Value, CultureInfo.InvariantCulture))))
            .Where(x => x.size < 11)
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.size}")
            .ToList();
        Assert.True(small.Count == 0, string.Join(Environment.NewLine, small));
    }

    /// <summary>A 1366 × 768 laptop at 125% has about 1093 × 580 to give a window once
    /// the taskbar is gone. The old minimum of 1100 × 620 did not fit on it at all.</summary>
    [Fact]
    public void The_window_fits_on_a_small_laptop()
    {
        var window = Source("Views", "MainWindow.axaml");
        var width = double.Parse(MinSize().Match(window).Groups["w"].Value, CultureInfo.InvariantCulture);
        var height = double.Parse(MinSize().Match(window).Groups["h"].Value, CultureInfo.InvariantCulture);
        Assert.True(width <= 900, $"MinWidth {width}");
        Assert.True(height <= 540, $"MinHeight {height}");
    }

    [Fact]
    public void Sort_headings_say_which_way_the_list_runs()
    {
        var byName = AudienceSort.ByName;
        Assert.Equal("NAME ▲", SortHeading.Label(AudienceSortKey.Name, "NAME", byName));
        Assert.Equal("NAME ▼", SortHeading.Label(AudienceSortKey.Name, "NAME", byName.Reversed()));
        Assert.Equal("AGE", SortHeading.Label(AudienceSortKey.Age, "AGE", byName));
        Assert.Equal("Name, sorted A to Z", SortHeading.Spoken(AudienceSortKey.Name, "Name", byName));
        Assert.Equal("Name, sorted Z to A", SortHeading.Spoken(AudienceSortKey.Name, "Name", byName.Reversed()));
        Assert.Equal("Age, sorted oldest first",
            SortHeading.Spoken(AudienceSortKey.Age, "Age", AudienceSort.ByAge.Reversed()));
        Assert.Equal("Age, press to sort by it", SortHeading.Spoken(AudienceSortKey.Age, "Age", byName));
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        static double Channel(string hex, int at)
        {
            var c = int.Parse(hex.AsSpan(at, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(hex, 1) + 0.7152 * Channel(hex, 3) + 0.0722 * Channel(hex, 5);
    }

    [GeneratedRegex("""<ResourceDictionary x:Key="(?<key>[^"]+)">(?<body>.*?)</ResourceDictionary>""", RegexOptions.Singleline)]
    private static partial Regex ThemeBlock();

    [GeneratedRegex("""<SolidColorBrush x:Key="(?<name>\w+)"\s+Color="(?<colour>#[0-9A-Fa-f]{6})"/>""")]
    private static partial Regex Brush();

    /// <summary>"#FFF", "#FFFFFF", "#80FFFFFF" in a value — not "&#x2713;", which is a
    /// character, and not a colour.</summary>
    [GeneratedRegex(""""="\s*#[0-9A-Fa-f]{3,8}\s*"|(Value|Foreground|Background|BorderBrush|Color)="(White|Black|Red|Blue|Green|Gray|Grey)"""")]
    private static partial Regex ColourLiteral();

    [GeneratedRegex(""""FontSize="(?<size>[0-9.]+)"|Property="FontSize" Value="(?<size>[0-9.]+)"""")]
    private static partial Regex FontSize();

    [GeneratedRegex(""""MinWidth="(?<w>[0-9.]+)" MinHeight="(?<h>[0-9.]+)"""")]
    private static partial Regex MinSize();
}
