using System.Diagnostics;
using UglyToad.PdfPig;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>The bottom of the reading stack: repeated records found by anchoring on the
/// contact details. See <see cref="RecordReader"/>.</summary>
public sealed class RecordReaderTests
{
    private static readonly string[] Given = ["Adelaide", "Barnaby", "Verity", "Dell", "Miriam", "Rowan", "Tavish", "Pippa"];
    private static readonly string[] Family = ["Ashgrove", "Quilley", "Winslade", "Crowther", "Ashby", "Fenwick"];

    /// <summary>Cards two across, five down, on each page — with, if asked, the same
    /// help address printed in the same place at the foot of every page.</summary>
    private static byte[] Cards(int pages, bool footer = false)
    {
        var all = new List<IReadOnlyList<(double, double, string)>>();
        var n = 0;
        for (var p = 0; p < pages; p++)
        {
            var words = new List<(double, double, string)>();
            for (var row = 0; row < 5; row++)
                for (var col = 0; col < 2; col++, n++)
                {
                    var x = 60 + col * 260;
                    var y = 720 - row * 130;
                    words.Add((x, y, $"{Given[n % Given.Length]} {Family[n / Given.Length % Family.Length]}"));
                    words.Add((x, y - 16, $"p{n}@example.com"));
                    words.Add((x, y - 32, $"(435) 555-01{n % 100:00}"));
                }
            if (footer) words.Add((60, 40, "Questions? help.desk@example.org"));
            all.Add(words);
        }
        return TableReadingTests.Pdf([.. all]);
    }

    private static IReadOnlyList<IReadOnlyList<TextLine>> Lines(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. Enumerable.Range(1, document.NumberOfPages)
            .Select(i => PdfTableReader.ReadLines(document.GetPage(i)))];
    }

    [Fact]
    public void Reads_a_card_per_person()
    {
        var rows = RecordReader.Read(Lines(Cards(2)));
        Assert.NotNull(rows);
        Assert.Equal(20, rows.Count);
        Assert.Equal("Adelaide Ashgrove", rows[0].Cell(0));
        Assert.Equal("p0@example.com", rows[0].Cell(1));
    }

    [Fact]
    public void An_address_printed_in_the_same_place_on_every_page_is_not_a_person()
    {
        // A help address in the footer made one extra "person" per page.
        var rows = RecordReader.Read(Lines(Cards(3, footer: true)));
        Assert.NotNull(rows);
        Assert.Equal(30, rows.Count);
        Assert.DoesNotContain(rows, r => r.Cell(1) == "help.desk@example.org");
    }

    [Fact]
    public void Two_people_sharing_an_address_are_both_kept()
    {
        var pdf = TableReadingTests.Pdf(
        [
            (60, 700, "Rowan & Marisol Ashgrove"), (300, 700, "ashgroves@example.com"),
            (60, 670, "Barnaby Quilley"), (300, 670, "b.quilley@example.com"),
            (60, 640, "Verity Winslade"), (300, 640, "v.winslade@example.com"),
        ]);
        var rows = RecordReader.Read(Lines(pdf));

        Assert.NotNull(rows);
        Assert.Equal(
            ["Rowan Ashgrove", "Marisol Ashgrove", "Barnaby Quilley", "Verity Winslade"],
            rows.Select(r => r.Cell(0)));
        Assert.Equal("ashgroves@example.com", rows[1].Cell(1));
    }

    [Fact]
    public void Reads_three_hundred_pages_in_a_few_seconds()
    {
        // Every run used to be compared with every anchor in the whole document, so the
        // time grew with the square of the length: a few hundred pages took minutes.
        var lines = Lines(Cards(300));

        var clock = Stopwatch.StartNew();
        var rows = RecordReader.Read(lines);
        clock.Stop();

        Assert.NotNull(rows);
        Assert.Equal(3000, rows.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Stops_when_asked()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(() => RecordReader.Read(Lines(Cards(1)), stop.Token));
    }
}
