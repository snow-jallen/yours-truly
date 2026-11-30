using System.Diagnostics;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>What an address and a number look like, asked the same way by every reader.</summary>
public sealed class ContactPatternsTests
{
    [Theory]
    [InlineData("Han Solo (435) 555-0101", "(435) 555-0101")]
    [InlineData("tel 435.555.0102 home", "435.555.0102")]
    [InlineData("+1 435 555 0103", "+1 435 555 0103")]
    // A file of people outside North America has to be readable at all.
    [InlineData("Ottilie Brandt +44 20 7946 0958", "+44 20 7946 0958")]
    [InlineData("+61 491 570 156", "+61 491 570 156")]
    [InlineData("+49 (0)30 5550 1234", "+49 (0)30 5550 1234")]
    public void Finds_a_phone_number(string text, string expected) =>
        Assert.Equal(expected, ContactPatterns.FindPhone(text));

    [Theory]
    [InlineData("REF-0042")]
    [InlineData("12345")]
    [InlineData("+44 20")]          // too short to be anybody's number
    [InlineData("2026-11-29")]
    public void Does_not_find_a_phone_number_in_what_is_not_one(string text) =>
        Assert.Null(ContactPatterns.FindPhone(text));

    [Fact]
    public void Drops_a_trailing_group_that_makes_a_number_too_long()
    {
        // The pattern is greedy, and a year printed after the number is not part of it.
        Assert.Equal("+44 20 7946 0958", ContactPatterns.FindPhone("+44 20 7946 0958 2024 1999"));
    }

    [Theory]
    [InlineData("a@example.com", true)]
    [InlineData("first.last+tag@sub.example.org", true)]
    [InlineData("a@example.com b@example.com", false)]
    [InlineData("a@example.org" + "b@example.org", false)]   // two addresses fused together
    [InlineData("a@@example.com", false)]
    [InlineData("example.com", false)]
    public void Knows_a_value_that_is_one_address_and_nothing_else(string text, bool expected) =>
        Assert.Equal(expected, ContactPatterns.IsEmail(text));

    [Fact]
    public void A_hostile_line_is_matched_in_linear_time()
    {
        // Text comes out of a file somebody else made. A line built to make a
        // backtracking engine go polynomial must come back quickly, and a line longer
        // than any person is matched only as far as is worth matching.
        var hostile = string.Concat(Enumerable.Repeat("a.", 50_000)) + "@";
        var digits = string.Concat(Enumerable.Repeat("1 ", 50_000));

        var clock = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            ContactPatterns.FindEmail(hostile);
            ContactPatterns.IsEmail(hostile);
            ContactPatterns.FindPhone(digits);
            ContactPatterns.FindPhone("+" + digits);
        }
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"took {clock.Elapsed}");
    }

    [Fact]
    public void Clips_a_line_past_the_longest_worth_reading()
    {
        Assert.Equal(ContactPatterns.LongestLine, ContactPatterns.Clip(new string('x', 5000)).Length);
        Assert.Equal("short", ContactPatterns.Clip("short"));
    }
}

/// <summary>Splitting measurements into two heaps — the one question behind telling a
/// wrapped line from a new row and a space from a column edge.</summary>
public sealed class HeapsTests
{
    [Fact]
    public void Splits_two_clear_heaps_between_them()
    {
        double[] gaps = [6.4, 6.4, 6.5, 6.3, 23, 23.2, 22.8, 23.1];
        var split = Heaps.Split(gaps);
        Assert.NotNull(split);
        Assert.InRange(split.Value, 6.5, 22.8);
    }

    [Fact]
    public void Refuses_one_heap()
    {
        // A page of single-line rows: any split of it cuts rows in half.
        double[] gaps = [20, 20.1, 19.9, 20.2, 20, 19.8, 20.05];
        Assert.Null(Heaps.Split(gaps));
    }

    [Fact]
    public void Refuses_a_heap_too_small_to_be_believed()
    {
        // Two wrapped rows among forty are not evidence of anything.
        var gaps = Enumerable.Repeat(20.0, 40).Concat([6.4, 6.4]).ToList();
        Assert.Null(Heaps.Split(gaps));
    }

    [Fact]
    public void Refuses_too_few_measurements() => Assert.Null(Heaps.Split([1, 10, 1, 10]));

    [Fact]
    public void Row_break_falls_back_to_a_line_and_a_half_on_a_page_with_nothing_wrapped()
    {
        var lines = PdfLines.Of(10,
            (50, 700, "Ada"), (50, 680, "Bea"), (50, 660, "Cal"), (50, 640, "Dot"),
            (50, 620, "Eve"), (50, 600, "Fay"), (50, 580, "Gus"));
        Assert.Equal(15.5, PdfTableReader.RowBreak(lines), 1);
    }
}
