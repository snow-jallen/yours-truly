namespace YoursTruly.Core.Import;

/// <summary>The columns a file prints, read off its own heading row.
///
/// The app used to be told the headings to expect, one set per report it had been
/// taught. It is told nothing now: any line that names two of the things a list of
/// people is built around — a name, an e-mail address, a phone number — is taken as the
/// heading row, and every other phrase on it becomes a column too. That is what lets a
/// soccer roster and a class list work as well as the report this started with; a
/// column nothing recognises is offered to the user as a group rather than refused.</summary>
public sealed record HeadingRow(IReadOnlyList<string> Headings, ColumnLayout Layout, double Baseline)
{
    /// <summary>Where each heading's text ends, left to right. A heading centred over
    /// its column starts to the right of the column's cells; this, with
    /// <see cref="Headings.FitToBody"/>, is what finds where the column really starts.</summary>
    public IReadOnlyList<double> Ends { get; init; } = [];

    /// <summary>How many of this row's headings name something a list of people is
    /// built around. Two is the bar for believing it is the heading row at all.</summary>
    public int NamesPeople => Headings.Count(FieldGuess.NamesAPerson);
}

public static class Headings
{
    /// <summary>Below this many of a file's own field names on one row, it is some
    /// other table — a summary, a key, a smaller table printed above the people.</summary>
    private const int Needed = 2;

    // Where a line does not have enough words to say for itself, a gap wider than
    // Measures.PhraseSpace of the text size is the edge of a column rather than a space
    // inside a heading. Only a fallback: one real export sets "Birth Date", "Phone
    // Number" and "Email" four points apart on eight point text, which is narrower than
    // two spaces, and any fixed threshold that keeps them apart splits "Birth Date"
    // down the middle. Lines with enough words are measured instead.

    /// <summary>A gap wider than the text size is not a space, whatever else is true,
    /// so it is left out of the measuring rather than allowed to skew it. One column
    /// gap of 1.35 times the size was enough to drag the split past the tight columns
    /// beside it and run three headings into one.</summary>
    private const double Arguable = 1.0;

    /// <summary>Two phrases starting within this fraction of the text size of each other
    /// are the same column, stacked. "Preferred" over "Name" is one heading, printed on
    /// two lines because the column is narrow.</summary>
    private const double SameColumn = 0.5;

    /// <summary>The heading row this group of lines is, or null for any other group —
    /// which is every group on a body page.</summary>
    public static HeadingRow? Detect(IReadOnlyList<TextLine> group)
    {
        if (group.Count == 0) return null;

        var size = group.Select(l => l.TextSize).Where(s => s > 0).DefaultIfEmpty(12).Max();
        var tolerance = Math.Max(2.0, size * SameColumn);

        // Phrases from every line of the group, top line first, so a column printed on
        // two lines reads in the order it was written. Two phrases are one stacked
        // heading when they start together or — for a heading centred over its column —
        // when their middles line up.
        var columns = new List<Stack>();
        foreach (var line in group.OrderByDescending(l => l.Baseline))
            foreach (var phrase in Phrases(line, size))
            {
                var middle = (phrase.X + phrase.End) / 2;
                var existing = columns.FirstOrDefault(c =>
                    Math.Abs(c.X - phrase.X) <= tolerance || Math.Abs(c.Middle - middle) <= tolerance);
                if (existing is null) columns.Add(new Stack(phrase));
                else existing.Add(phrase);
            }

        if (columns.Count < Needed) return null;

        var ordered = columns.OrderBy(c => c.X).ToList();
        var headings = ordered.Select(c => string.Join(' ', c.Parts)).ToList();
        var layout = ColumnLayout.From([.. ordered.Select(c => c.X)]);
        if (layout is null) return null;

        var row = new HeadingRow(headings, layout, group.Min(l => l.Baseline))
        {
            Ends = [.. ordered.Select(c => c.End)],
        };
        return row.NamesPeople >= Needed ? row : null;
    }

    /// <summary>The phrases stacked into one heading, and the span they cover.</summary>
    private sealed class Stack(Word first)
    {
        public double X { get; private set; } = first.X;
        public double End { get; private set; } = first.End;
        public double Middle { get; } = (first.X + first.End) / 2;
        public List<string> Parts { get; } = [first.Text];

        public void Add(Word phrase)
        {
            Parts.Add(phrase.Text);
            X = Math.Min(X, phrase.X);
            End = Math.Max(End, phrase.End);
        }
    }

    /// <summary>The fewest of the body's rows a left edge has to be shared by before it
    /// is believed to be a column's: a share, and never fewer than two.</summary>
    private const double EdgeShare = 0.3;

    /// <summary>Moves each column's edge to where its cells actually start.
    ///
    /// The headings say what the columns are called and roughly where; the cells say
    /// exactly where. They agree when the headings are left-aligned like the cells,
    /// and they do not when a heading is centred over its column — then the heading
    /// starts well to the right of the cells under it, every cell's first characters
    /// fall into the column before, and the first column's cells start left of the
    /// table's apparent edge and are thrown away as page furniture.
    ///
    /// So the body is asked: every run's left edge is collected, edges shared by enough
    /// rows are believed, and each column takes the believed edge nearest its heading
    /// that lies after the previous heading ends and no further right than its own
    /// heading starts. A column with no such edge keeps its heading's position, which
    /// is exactly what happens for left-aligned headings.</summary>
    public static HeadingRow FitToBody(HeadingRow heading, IReadOnlyList<TextLine> body, int rows)
    {
        if (rows < 2 || heading.Ends.Count != heading.Layout.Count) return heading;

        var size = Measures.Median(body.Select(l => l.TextSize).Where(s => s > 0), 12);
        var starts = body
            .SelectMany(l => l.Runs(size * Measures.PhraseSpace).Select(r => (r.X, l.Baseline)))
            .OrderBy(s => s.X)
            .ToList();
        if (starts.Count == 0) return heading;

        // Left edges within a point and a half of each other are one edge; it is
        // believed when enough different lines start a run on it.
        var needed = Math.Max(2, (int)Math.Ceiling(rows * EdgeShare));
        var edges = new List<double>();
        var cluster = new List<(double X, double Baseline)> { starts[0] };
        void Close()
        {
            if (cluster.Select(c => Math.Round(c.Baseline, 1)).Distinct().Count() >= needed)
                edges.Add(cluster.Min(c => c.X));
        }
        for (var i = 1; i < starts.Count; i++)
        {
            if (starts[i].X - starts[i - 1].X > Measures.CellSlack)
            {
                Close();
                cluster = [];
            }
            cluster.Add(starts[i]);
        }
        Close();

        var positions = heading.Layout.Positions;
        var fitted = new double[positions.Count];
        for (var c = 0; c < positions.Count; c++)
        {
            var after = c == 0 ? double.NegativeInfinity : heading.Ends[c - 1];
            var upTo = positions[c] + Measures.CellSlack;
            var candidates = edges.Where(e => e > after && e <= upTo).ToList();
            fitted[c] = candidates.Count == 0 ? positions[c] : candidates.Max();
        }

        return ColumnLayout.From(fitted) is { } layout ? heading with { Layout = layout } : heading;
    }

    /// <summary>The headings on one line: words joined up while they are only a space
    /// apart, so "Phone Number" is one column and not two.
    ///
    /// A phrase carrying an @ or made mostly of digits is not a heading. Without that,
    /// a body row holding somebody called <c>name@example.com</c> reads as a line that
    /// names a person, and the first row of data is mistaken for the heading.</summary>
    private static IReadOnlyList<Word> Phrases(TextLine line, double size)
    {
        var words = line.Words();

        // The spaces inside the headings and the gaps between them are two heaps of
        // measurement, and a line carrying enough of both says where the split is
        // without being told. Only a line too sparse to cluster falls back to a rule.
        // Only the narrow gaps are worth clustering. A space is never much over half
        // the point size, so anything well above that is a column edge whatever else is
        // true — and leaving the huge ones in drags the split up until it swallows the
        // tight columns, which is the bug this is here to avoid.
        var gaps = new List<double>();
        for (var i = 1; i < words.Count; i++)
        {
            var between = Math.Max(0, words[i].X - words[i - 1].End);
            if (between <= size * Arguable) gaps.Add(between);
        }

        var gap = Heaps.Split(gaps) ?? size * Measures.PhraseSpace;
        return [.. line.Runs(gap).Where(CouldBeAHeading)];
    }

    private static bool CouldBeAHeading(Word word) =>
        !word.Text.Contains('@', StringComparison.Ordinal)
        && word.Text.Count(char.IsDigit) <= 2
        && word.Text.Any(char.IsLetter);
}
