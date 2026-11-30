namespace YoursTruly.Core.Import;

/// <summary>Splitting a pile of measurements into two heaps, when it is two heaps.
///
/// Asked of two different things: the gaps between lines, where the heaps are "inside a
/// wrapped row" and "between rows" (<see cref="PdfTableReader.RowBreak"/>), and the gaps
/// between words on a heading, where they are "a space inside a heading" and "the edge
/// of a column" (<see cref="Headings"/>). Both are the same question, and neither has an
/// answer that can be written down in advance — one real export packs its headings
/// under two spaces apart.</summary>
public static class Heaps
{
    /// <summary>How much bigger the upper heap's average has to be than the lower's
    /// before the two are believed to be different things. A page of single-line rows
    /// splits into two heaps whose averages are within a few percent of each other; a
    /// page with wrapped cells does not come close to this.</summary>
    private const double Separated = 1.35;

    /// <summary>The smallest either heap may be before the split is disbelieved, as a
    /// count and as a share. A page whose rows are all one line has no small heap, and
    /// the largest gap on it — the last row before the footer, say — is otherwise split
    /// off on its own and every row on the page swallows the next.</summary>
    private const int Fewest = 3;
    private const double LeastShare = 0.2;

    /// <summary>The threshold between two heaps of measurements, or null when there is
    /// only one heap and nothing to split. Otsu's method: the split with the greatest
    /// between-class variance.</summary>
    public static double? Split(IReadOnlyList<double> values)
    {
        if (values.Count < Fewest * 2) return null;

        var sorted = values.OrderBy(v => v).ToList();
        var total = sorted.Sum();

        double best = 0, belowSum = 0;
        double? at = null;
        for (var i = 0; i < sorted.Count - 1; i++)
        {
            belowSum += sorted[i];
            if (sorted[i + 1] - sorted[i] <= 0) continue;

            var below = i + 1;
            var above = sorted.Count - below;
            var meanBelow = belowSum / below;
            var meanAbove = (total - belowSum) / above;

            var spread = below * (double)above * Math.Pow(meanBelow - meanAbove, 2);
            if (spread <= best) continue;

            // The strongest split wins, and then has to be worth believing — not the
            // strongest believable one. If the clearest division in the data is one
            // that cannot be trusted, the data is not cleanly in two heaps and no
            // division should be trusted: two wrapped rows among forty is not evidence
            // of anything, and the fallback handles it far better than the next-best
            // split, which would put the line between two kinds of row gap.
            best = spread;
            at = Believable(below, above, sorted.Count) && meanAbove / meanBelow >= Separated
                ? (sorted[i] + sorted[i + 1]) / 2
                : null;
        }

        return at;
    }

    private static bool Believable(int below, int above, int total) =>
        below >= Fewest && above >= Fewest
        && below >= total * LeastShare && above >= total * LeastShare;
}

/// <summary>The handful of distances, as fractions of the text size or in points, that
/// more than one reader relies on. Kept together so that two readers cannot quietly
/// disagree about what a space is.</summary>
internal static class Measures
{
    /// <summary>Points a glyph may start to the left of the column it belongs to.
    /// Without this slack the opening bracket of "(435) 555-0100" lands in the column
    /// before the phone.</summary>
    public const double CellSlack = 1.5;

    /// <summary>Words closer than this fraction of the text size are one phrase. A space
    /// is about 0.28 of the point size, so this is a little under two of them.</summary>
    public const double PhraseSpace = 0.45;

    /// <summary>Words closer than this fraction of the text size are one run of a
    /// record. Wider than a phrase, because a record's runs are separated by columns,
    /// not by spaces.</summary>
    public const double RunSpace = 1.2;

    /// <summary>Two text sizes within this many points of each other are the same size.
    /// PDF writers round sizes differently; a size and the same size scaled are never
    /// more than half a point apart.</summary>
    public const double SameSize = 0.6;

    /// <summary>The middle value, or <paramref name="otherwise"/> when there are none.</summary>
    public static double Median(IEnumerable<double> values, double otherwise)
    {
        var sorted = values.OrderBy(v => v).ToList();
        return sorted.Count == 0 ? otherwise : sorted[sorted.Count / 2];
    }
}
