namespace YoursTruly.Tests;

/// <summary>Tables nobody laid out by hand: a seeded random choice of columns, widths,
/// spacing and heading alignment, written to a PDF and read back. Whatever went in has
/// to come out, cell for cell. Seeded, so a failure names the case that broke and
/// reproduces it.</summary>
public sealed class TableRoundTripTests
{
    private static readonly string[] Given = ["Adelaide", "Barnaby", "Verity", "Dell", "Miriam", "Rowan", "Odile", "Casimir"];
    private static readonly string[] Family = ["Ashgrove", "Quilley", "Winslade", "Crowther", "Ashby", "Fenwick", "Brandt"];
    private static readonly string[] Teams = ["U12 Blue", "U14 Red", "Seniors", "Choir", ""];
    private static readonly string[] Notes = ["Keeper", "Drives on Tuesdays", "", "New this year"];

    public static TheoryData<int> Seeds() => [.. Enumerable.Range(1, 60)];

    [Theory]
    [MemberData(nameof(Seeds))]
    public void Whatever_is_written_comes_back(int seed)
    {
        var random = new Random(seed);

        // Name, Email and Phone always, in a random order, plus up to two others.
        var columns = new List<(string Heading, Func<int, string> Value)>
        {
            ("Name", i => $"{Given[i % Given.Length]} {Family[(i * 3 + seed) % Family.Length]}"),
            ("Email", i => $"person{i}.s{seed}@example.com"),
            ("Phone", i => random.Next(4) == 0 ? "" : $"(435) 555-01{i % 100:00}"),
        };
        if (random.Next(2) == 0) columns.Add(("Team", i => Teams[(i + seed) % Teams.Length]));
        if (random.Next(2) == 0) columns.Add(("Notes", i => Notes[(i * 7 + seed) % Notes.Length]));
        columns = [.. columns.OrderBy(_ => random.Next())];

        var rows = random.Next(3, 12);
        var values = Enumerable.Range(0, rows).Select(i => columns.Select(c => c.Value(i)).ToArray()).ToArray();

        // Each column as wide as its widest value plus some room, at roughly half the
        // point size per character; headings either on the column's edge or centred.
        const double size = 10;
        var centred = random.Next(2) == 0;
        var widths = Enumerable.Range(0, columns.Count)
            .Select(c => Math.Max(columns[c].Heading.Length, values.Max(v => v[c].Length)) * size * 0.6
                         + random.Next(12, 40))
            .ToArray();
        var lefts = new double[columns.Count];
        lefts[0] = random.Next(30, 60);
        for (var c = 1; c < columns.Count; c++) lefts[c] = lefts[c - 1] + widths[c - 1];

        var words = new List<(double, double, string)>();
        for (var c = 0; c < columns.Count; c++)
        {
            var headingWidth = columns[c].Heading.Length * size * 0.55;
            var x = centred ? lefts[c] + (widths[c] - headingWidth) / 2 : lefts[c];
            words.Add((x, 740, columns[c].Heading));
        }
        // Rows at least 1.7 times the text size apart: every file measured puts them
        // 1.68 to 3.5 apart, and a page where every row is closer than the 1.55 the
        // reader falls back on is one it is documented not to split (architecture.md).
        var gap = random.Next(17, 30);
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns.Count; c++)
                words.Add((lefts[c], 740 - gap * (r + 1) - 6, values[r][c]));

        var sheet = SheetHelp.Read(TableReadingTests.Pdf(words), $"random-{seed}.pdf");

        var where = $"seed {seed}: {(centred ? "centred" : "left")} headings, gap {gap}, columns "
                  + string.Join(" | ", columns.Select((c, i) => $"{c.Heading}@{lefts[i]:0}"));
        Assert.True(columns.Select(c => c.Heading).SequenceEqual(sheet.Columns),
            $"{where}: read columns {string.Join(" | ", sheet.Columns)}");
        Assert.True(rows == sheet.Rows.Count, $"{where}: {sheet.Rows.Count} rows, not {rows}");
        for (var r = 0; r < rows; r++)
            Assert.True(values[r].SequenceEqual(sheet.Rows[r].Cells),
                $"{where}: row {r} read as [{string.Join(" | ", sheet.Rows[r].Cells)}], " +
                $"written as [{string.Join(" | ", values[r])}]");
    }
}
