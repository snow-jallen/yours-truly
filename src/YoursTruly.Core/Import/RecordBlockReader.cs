namespace YoursTruly.Core.Import;

/// <summary>Reads a printed directory that is not a table: blocks of people, several
/// to a line, laid out down the page like a phone book.
///
/// The shape it is looking for is a household — a heading carrying the surname, then
/// the people under it in side-by-side bands, each with their own details beneath them:
///
///     Ashgrove, Rowan &amp; Marisol June                      12 Larkspur Lane
///       Rowan                              Marisol June
///       Choir Director            Garden Volunteer
///       (435) 555-0131                     Reading Tutor
///       rowan.ashgrove@example.com       (801) 555-0132
///       Pippa June      Fenwick Rowan
///
/// Read as lines that is nonsense: the two adults share every line, so their names,
/// their callings and their numbers all run together and one of them disappears. Read
/// as bands it comes apart cleanly, because a person's name and their details share an
/// x position and nothing else on the page does.
///
/// Three text sizes carry the whole structure, and they are read off the document
/// rather than written down: the heading, the names, and the details under them.</summary>
public static class RecordBlockReader
{
    /// <summary>Two runs within this many points of each other are in the same band.
    /// Bands on a real printout are a hundred points apart; the slack is for a name
    /// that starts a shade left of the detail beneath it.</summary>
    private const double BandWidth = 12;

    /// <summary>A gap this many times the text size splits one person's run from the
    /// next person's, across the page. Generous, because the gap between bands is
    /// enormous and the gap inside a name is one space.</summary>
    private const double BetweenBands = 3.0;

    /// <summary>Below this many households it is not this kind of document, and the
    /// caller should try something else.</summary>
    private const int FewestBlocks = 3;

    private sealed record Run(double X, double Y, double Size, string Text, int Page);

    /// <summary>The people this document holds, or null when it is not laid out this
    /// way at all.</summary>
    public static IReadOnlyList<SheetRow>? Read(
        IReadOnlyList<IReadOnlyList<TextLine>> pages, CancellationToken cancellation = default)
    {
        var runs = Split(pages);
        if (runs.Count == 0) return null;

        if (HeadingSize(runs) is not double heading) return null;
        if (NameAndDetail(runs, heading) is not var (nameSize, detailSize)) return null;

        var people = new List<SheetRow>();
        var blocks = 0;
        string? surname = null;
        var block = new List<Run>();

        foreach (var run in runs)
        {
            cancellation.ThrowIfCancellationRequested();
            if (Same(run.Size, heading) && run.Text.Contains(',', StringComparison.Ordinal))
            {
                people.AddRange(PeopleIn(block, surname, nameSize, detailSize));
                block.Clear();
                surname = run.Text.Split(',')[0].Trim();
                blocks++;
                continue;
            }
            block.Add(run);
        }
        people.AddRange(PeopleIn(block, surname, nameSize, detailSize));

        return blocks >= FewestBlocks && people.Count >= FewestBlocks ? people : null;
    }

    /// <summary>Every line broken into the runs standing side by side on it, in reading
    /// order down the document.</summary>
    private static List<Run> Split(IReadOnlyList<IReadOnlyList<TextLine>> pages)
    {
        var runs = new List<Run>();
        for (var page = 0; page < pages.Count; page++)
            foreach (var line in pages[page])
            {
                var size = line.TextSize;
                if (size <= 0) continue;
                foreach (var run in line.Runs(size * BetweenBands))
                    runs.Add(new Run(run.X, line.Baseline, size, ContactPatterns.Clip(run.Text), page + 1));
            }
        return runs;
    }

    /// <summary>The size a household heading is set in.
    ///
    /// Found by what it says rather than by how big it is: it carries a surname and a
    /// comma, over and over. The biggest text on these pages is the page header, which
    /// is on every page and is not a household.</summary>
    private static double? HeadingSize(List<Run> runs)
    {
        var candidates = runs
            .GroupBy(r => Math.Round(r.Size))
            .Where(g => g.Count() >= FewestBlocks
                     && g.Count(r => r.Text.Contains(',', StringComparison.Ordinal)) * 2 > g.Count())
            .OrderByDescending(g => g.Key)
            .ToList();

        return candidates.Count == 0 ? null : candidates[0].Key;
    }

    /// <summary>The two sizes under the heading that carry the people: the commonest
    /// two, larger first. On the document this was written for they are the names and
    /// the callings, and the addresses — set between the two — fall out of the
    /// reckoning, which is exactly where Yours Truly wants them.</summary>
    private static (double Name, double Detail)? NameAndDetail(List<Run> runs, double heading)
    {
        var sizes = runs
            .Where(r => Math.Round(r.Size) < heading)
            .GroupBy(r => Math.Round(r.Size))
            .Where(g => g.Count() >= FewestBlocks)
            .OrderByDescending(g => g.Count())
            .Take(2)
            .Select(g => g.Key)
            .OrderByDescending(s => s)
            .ToList();

        return sizes.Count < 2 ? null : (sizes[0], sizes[1]);
    }

    /// <summary>The people in one household. A name starts a person and the details
    /// beneath it in the same band belong to them, until the next name in that band.</summary>
    private static IEnumerable<SheetRow> PeopleIn(
        List<Run> block, string? surname, double nameSize, double detailSize)
    {
        if (surname is null) yield break;

        var bands = Bands([.. block.Where(r => Same(r.Size, nameSize) || Same(r.Size, detailSize))]);

        foreach (var band in bands)
        {
            string? given = null;
            var page = 1;
            string mail = "", tel = "";

            foreach (var run in band.OrderBy(r => r.Page).ThenByDescending(r => r.Y))
            {
                if (Same(run.Size, nameSize))
                {
                    if (given is not null) yield return Person(surname, given, mail, tel, page);
                    given = run.Text;
                    page = run.Page;
                    mail = tel = "";
                    continue;
                }

                if (given is null) continue;
                if (mail.Length == 0 && ContactPatterns.FindEmail(run.Text) is { } m) mail = m;
                if (tel.Length == 0 && ContactPatterns.FindPhone(run.Text) is { } t) tel = t;
            }

            if (given is not null) yield return Person(surname, given, mail, tel, page);
        }
    }

    /// <summary>The runs split into bands standing side by side: sorted by x, and a new
    /// band wherever the next run starts more than <see cref="BandWidth"/> to the right
    /// of the last. Rounding x to a fixed grid instead put two runs a point apart into
    /// different bands whenever a grid line fell between them.</summary>
    private static List<List<Run>> Bands(List<Run> runs)
    {
        var bands = new List<List<Run>>();
        foreach (var run in runs.OrderBy(r => r.X))
        {
            if (bands.Count == 0 || run.X - bands[^1][^1].X > BandWidth) bands.Add([]);
            bands[^1].Add(run);
        }
        return bands;
    }

    private static SheetRow Person(string surname, string given, string mail, string tel, int page) =>
        new([$"{surname}, {given}", mail, tel], page);

    private static bool Same(double a, double b) => Math.Abs(a - b) < Measures.SameSize;

}
