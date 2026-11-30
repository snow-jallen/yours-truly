namespace YoursTruly.Core.Import;

/// <summary>Reads a page of repeated records — a table row, a card, a form, a stanza of
/// a mainframe dump — without being told which of those it is looking at.
///
/// This replaced a reader per layout, which is a race nobody wins: every unusual file
/// was a new family and a new reader, and the fallback underneath them all never failed,
/// so it hid every failure above it and imported fifteen people called "COMLINK MESSAGE
/// ADDRESS" behind a green button.
///
/// What generalises is not the layout but the fact of a repeating unit, and four things
/// follow from it:
///
///  1. <b>Anchor on the contact details.</b> An address announces itself, so n addresses
///     means n records. That alone fixes the counting — hunting line by line found 5 and
///     11 people in two files that hold 15.
///  2. <b>Give every run to its nearest anchor, in units taken from the anchors
///     themselves.</b> A table's records are wide and short, a grid of cards is neither.
///     Measuring the spacing rather than assuming it is what lets one rule fit both.
///  3. <b>Take the name from the front of a run</b> — see <see cref="PersonName"/>.
///  4. <b>Look for it at the offset the records agree on.</b> In a repeating layout every
///     record puts the name in the same place relative to its address, and that beats any
///     per-record guess: it is what tells a name column from an affiliation column, and
///     what lets a one-word name win over the "Rebel Alliance" printed beside it.
///
/// Everything is done a page at a time. Records never span pages, and comparing every
/// run with every anchor in the document made a few hundred pages take minutes.</summary>
public static class RecordReader
{
    /// <summary>Below this many anchors there is no repetition to find the pattern in.</summary>
    private const int FewestRecords = 2;

    /// <summary>How finely an offset is bucketed when records vote on where the name
    /// sits, as a fraction of the spacing between records.</summary>
    private const int Buckets = 4;

    /// <summary>Two anchors this close, in points, on different pages are the same thing
    /// printed in the same place — a header or a footer, not a person.</summary>
    private const double SamePlace = 2.0;

    private sealed record Run(double X, double Y, int Page, string Text, double Size);

    /// <summary>One record: its anchor and the runs nearest it.</summary>
    private sealed record Record(Run Anchor, List<Run> Own);

    /// <summary>The people on these pages, or null when there is no repeated record to
    /// be found.</summary>
    public static IReadOnlyList<SheetRow>? Read(
        IReadOnlyList<IReadOnlyList<TextLine>> pages, CancellationToken cancellation = default)
    {
        var byPage = Split(pages);
        if (byPage.All(p => p.Count == 0)) return null;

        // An address is the better anchor — it is unique to a person and unmistakable.
        // A phone number will do where a file carries no addresses at all.
        var anchors = Anchors(byPage, ContactPatterns.HasEmail);
        var byEmail = anchors.Sum(a => a.Count) >= FewestRecords;
        if (!byEmail) anchors = Anchors(byPage, ContactPatterns.HasPhone);
        if (anchors.Sum(a => a.Count) < FewestRecords) return null;

        var (sx, sy) = Spacing(anchors);

        var records = new List<Record>();
        for (var p = 0; p < byPage.Count; p++)
        {
            cancellation.ThrowIfCancellationRequested();
            records.AddRange(Partition(byPage[p], anchors[p], sx, sy));
        }
        var agreed = WhereTheNameSits(records, sx, sy);

        var people = new List<SheetRow>();
        foreach (var record in records)
        {
            cancellation.ThrowIfCancellationRequested();
            var anchor = record.Anchor;
            var mail = byEmail
                ? ContactPatterns.FindEmail(anchor.Text) ?? ""
                : record.Own.Select(r => ContactPatterns.FindEmail(r.Text)).FirstOrDefault(m => m is not null) ?? "";
            var tel = byEmail
                ? record.Own.Select(r => ContactPatterns.FindPhone(r.Text)).FirstOrDefault(m => m is not null) ?? ""
                : ContactPatterns.FindPhone(anchor.Text) ?? "";

            // Two people sharing one address — "Rowan & Marisol Ashgrove" — are two
            // people. Each gets a row of their own with the same details, rather than
            // the second disappearing behind the first.
            var names = NamesFor(record, byPage[anchor.Page - 1], agreed, sx, sy);
            if (names.Count == 0) people.Add(new SheetRow(["", mail, tel], anchor.Page));
            foreach (var name in names) people.Add(new SheetRow([name, mail, tel], anchor.Page));
        }
        return people;
    }

    private static List<List<Run>> Split(IReadOnlyList<IReadOnlyList<TextLine>> pages)
    {
        var byPage = new List<List<Run>>();
        for (var page = 0; page < pages.Count; page++)
        {
            var runs = new List<Run>();
            foreach (var line in pages[page])
            {
                var size = line.TextSize;
                if (size <= 0) continue;
                foreach (var run in line.Runs(size * Measures.RunSpace))
                    runs.Add(new Run(run.X, line.Baseline, page + 1, ContactPatterns.Clip(run.Text), size));
            }
            byPage.Add(runs);
        }
        return byPage;
    }

    /// <summary>The runs on each page carrying a contact detail — less any that are
    /// printed at the same place on more than one page. The same address in the same
    /// spot on every page is the page's header or footer ("Questions? office@…"), and
    /// counting it made one extra person per page.</summary>
    private static List<List<Run>> Anchors(List<List<Run>> byPage, Func<string, bool> isContact)
    {
        var anchors = byPage.Select(p => p.Where(r => isContact(r.Text)).ToList()).ToList();
        if (anchors.Count < 2) return anchors;

        var seen = anchors
            .SelectMany(a => a)
            .GroupBy(r => r.Text.Trim().ToLowerInvariant())
            .Where(g => g.Select(r => r.Page).Distinct().Count() > 1)
            .SelectMany(g => g.Where(r => g.Any(o => o.Page != r.Page
                                                   && Math.Abs(o.X - r.X) <= SamePlace
                                                   && Math.Abs(o.Y - r.Y) <= SamePlace)))
            .ToHashSet();

        return seen.Count == 0 ? anchors : [.. anchors.Select(a => a.Where(r => !seen.Contains(r)).ToList())];
    }

    /// <summary>Two columns of records are at least this many text sizes apart; a
    /// smaller difference in where two anchors start is the jitter of one column.</summary>
    private const double ColumnApart = 4;

    /// <summary>How far apart records sit, across and down, measured from the anchors on
    /// each page and pooled, never across two pages, where a difference is not a
    /// distance.
    ///
    /// Across, only the gaps between columns of records count. Anchors in one column do
    /// not start at exactly the same x — an address follows a name of varying length —
    /// and a median taken over that jitter came out at three points where the columns
    /// were two hundred apart. Down, the same with the text size as the bar. Where there
    /// is no such gap — a single column — the smaller gaps are all there is.</summary>
    private static (double X, double Y) Spacing(List<List<Run>> anchors)
    {
        var size = Measures.Median(anchors.SelectMany(a => a).Select(a => a.Size), 10);

        static List<double> Gaps(List<List<Run>> anchors, Func<Run, double> at) =>
        [
            .. anchors.SelectMany(page =>
            {
                var sorted = page.Select(at).OrderBy(v => v).ToList();
                return sorted.Zip(sorted.Skip(1), (a, b) => b - a).Where(g => g > 1);
            }),
        ];

        static double Typical(List<double> gaps, double apart)
        {
            var real = gaps.Where(g => g >= apart).ToList();
            return Measures.Median(real.Count > 0 ? real : gaps, 1);
        }

        return (Typical(Gaps(anchors, a => a.X), size * ColumnApart),
                Typical(Gaps(anchors, a => a.Y), size));
    }

    /// <summary>Every run on a page to its nearest anchor on that page, distances
    /// measured in units of the spacing between records so that neither direction
    /// dominates by accident.</summary>
    private static List<Record> Partition(List<Run> runs, List<Run> anchors, double sx, double sy)
    {
        var records = anchors.Select(a => new Record(a, [])).ToList();
        if (records.Count == 0) return records;

        foreach (var run in runs)
        {
            var best = 0;
            var nearest = double.MaxValue;
            for (var i = 0; i < anchors.Count; i++)
            {
                var d = Squared(anchors[i], run, sx, sy);
                if (d >= nearest) continue;
                nearest = d;
                best = i;
            }
            records[best].Own.Add(run);
        }
        return records;
    }

    private static double Squared(Run a, Run b, double sx, double sy) =>
        Math.Pow((a.X - b.X) / sx, 2) + Math.Pow((a.Y - b.Y) / sy, 2);

    /// <summary>The offset from an anchor at which most records carry a name, or null
    /// when they do not agree on one.</summary>
    private static (int X, int Y)? WhereTheNameSits(List<Record> records, double sx, double sy)
    {
        var votes = new Dictionary<(int, int), int>();
        foreach (var record in records)
            foreach (var run in record.Own.Where(r => PersonName.LeadingName(r.Text) is not null))
            {
                var slot = Slot(record.Anchor, run, sx, sy);
                votes[slot] = votes.GetValueOrDefault(slot) + 1;
            }

        return votes.Count == 0 ? null : votes.OrderByDescending(v => v.Value).First().Key;
    }

    private static (int X, int Y) Slot(Run anchor, Run run, double sx, double sy) =>
        ((int)Math.Round((run.X - anchor.X) / sx * Buckets),
         (int)Math.Round((run.Y - anchor.Y) / sy * Buckets));

    /// <summary>This record's name — or names, where one run names two people.
    ///
    /// Looked for at the agreed offset across every run on the page, not only the ones
    /// this record was awarded: in a two-up directory both names on a line sit nearer
    /// the left-hand record, and an exclusive carve-up leaves the right-hand person with
    /// no name at all. Failing that, the first name in the record in reading order —
    /// and failing that, nothing, which the import screen says out loud rather than
    /// inventing something.</summary>
    private static IReadOnlyList<string> NamesFor(
        Record record, List<Run> page, (int X, int Y)? agreed, double sx, double sy)
    {
        if (agreed is { } slot)
            foreach (var run in page)
                if (Slot(record.Anchor, run, sx, sy) == slot && PersonName.LeadingNames(run.Text) is { Count: > 0 } found)
                    return found;

        return record.Own
            .OrderByDescending(r => r.Y).ThenBy(r => r.X)
            .Select(r => PersonName.LeadingNames(r.Text))
            .FirstOrDefault(n => n.Count > 0) ?? [];
    }
}
