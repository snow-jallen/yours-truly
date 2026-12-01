using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;

namespace YoursTruly.Core.Import;

/// <summary>Reads a PDF of people into rows and columns.
///
/// The app used to know three reports by name and refuse everything else. It now reads
/// any table whose heading row names two of the things a list of people is built
/// around, and, failing that, hunts the page for e-mail addresses and phone numbers.
/// What the columns mean is not decided here — that is the user's answer on the import
/// screen, and this class is careful to hand over what the file said rather than what
/// it might have meant.
///
/// Why this takes geometry at all: a PDF of a table contains no rules, no cell
/// boundaries and no reading order that matches the table. Pulling the text out
/// linearly interleaves the columns into nonsense. See docs/architecture.md.</summary>
public static class ContactSheetReader
{
    /// <summary>The largest file Yours Truly will open. A directory of thousands of people
    /// is a few megabytes; anything near this is not a list of people, and reading it
    /// would only hold the app up.</summary>
    public const long LargestFile = 50L * 1024 * 1024;

    /// <summary>The most pages Yours Truly will read. Every page is read into memory
    /// before any of it is understood, so a document claiming a million pages has to
    /// be turned away before it is opened rather than after.</summary>
    public const int MostPages = 1000;

    public static ContactSheet Read(string path) => Read(path, CancellationToken.None);

    public static ContactSheet Read(string path, CancellationToken cancellation)
    {
        using var stream = File.OpenRead(path);
        return Read(stream, Path.GetFileName(path), cancellation);
    }

    public static ContactSheet Read(Stream stream, string fileName) =>
        Read(stream, fileName, CancellationToken.None);

    /// <summary>Reads a file of people. The file is untrusted — it came from somewhere
    /// else — so it is refused, in words, if it is too big or has too many pages, and
    /// <paramref name="cancellation"/> stops a long read between pages.</summary>
    public static ContactSheet Read(Stream stream, string fileName, CancellationToken cancellation)
    {
        var bytes = Load(stream, fileName, cancellation);
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes.AsSpan()));

        // A spreadsheet already knows its rows and columns; only a PDF needs the
        // geometry below.
        if (SpreadsheetReader.Claims(bytes.AsSpan(), fileName))
            return SpreadsheetReader.Read(bytes, fileName, sha, cancellation);
        if (Path.GetExtension(fileName).Equals(".xls", StringComparison.OrdinalIgnoreCase))
            throw new ImportException(
                $"'{fileName}' is in the old Excel format, which Yours Truly cannot read. Open it in " +
                "Excel or Google Sheets and save it as .xlsx or as CSV, then import that.");

        using var document = Open(bytes, fileName);
        var pageCount = document.NumberOfPages;
        if (pageCount > MostPages)
            throw new ImportException(
                string.Create(CultureInfo.InvariantCulture,
                    $"'{fileName}' has {pageCount:N0} pages, which is more than Yours Truly can read " +
                    $"({MostPages:N0}). If it is a list of people, try exporting it in smaller parts."));

        var pages = new List<IReadOnlyList<TextLine>>();
        for (var number = 1; number <= pageCount; number++)
        {
            cancellation.ThrowIfCancellationRequested();
            pages.Add(PdfTableReader.ReadLines(document.GetPage(number)));
        }

        // The rhythm of the rows is a fact about the document, not about one page of
        // it. Worked out across all of them, because a last page holding two rows has
        // too few gaps on it to tell a wrapped cell from a new row.
        var rowBreak = PdfTableReader.RowBreak([.. pages.SelectMany(p => p)]);

        // A table if it has a heading row; a printed directory if it is blocks of
        // people in bands; and failing both, repeated records found by anchoring on
        // the contact details. In that order, because each knows more than the one
        // after it: a heading row says what the columns *mean*, which no amount of
        // geometry can work out, and a directory's households carry people with no
        // contact details at all, whom anchoring would never see.
        var sheet = ReadTable(pages, rowBreak, pageCount, fileName, sha, cancellation)
                 ?? ReadDirectory(pages, pageCount, fileName, sha, cancellation)
                 ?? ReadAnchored(pages, pageCount, fileName, sha, cancellation);

        return sheet ?? throw new ImportException(
            $"Yours Truly could not find any people in '{fileName}'. It looks for a table with a heading " +
            "row naming at least two of name, email and phone — or, failing that, for email addresses " +
            "and phone numbers anywhere on the page. A scanned picture of a list has no text in it at " +
            "all, so it cannot be read this way.");
    }

    /// <summary>The whole file, read once and no further than <see cref="LargestFile"/>.
    /// The buffer is handed on as it is rather than copied again.</summary>
    internal static ArraySegment<byte> Load(Stream stream, string fileName, CancellationToken cancellation)
    {
        if (stream.CanSeek && stream.Length - stream.Position > LargestFile) throw TooLarge(fileName);

        var buffer = new MemoryStream(stream.CanSeek ? (int)(stream.Length - stream.Position) : 0);
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            cancellation.ThrowIfCancellationRequested();
            if (buffer.Length + read > LargestFile) throw TooLarge(fileName);
            buffer.Write(chunk, 0, read);
        }
        return buffer.TryGetBuffer(out var segment) ? segment : buffer.ToArray();
    }

    private static ImportException TooLarge(string fileName) => new(
        $"'{fileName}' is larger than Yours Truly can read (over {LargestFile / (1024 * 1024)} MB). " +
        "A list of people is usually far smaller than that — check this is the right file, or " +
        "export the list again with fewer columns or in parts.");

    private static PdfDocument Open(ArraySegment<byte> bytes, string fileName)
    {
        try
        {
            return PdfDocument.Open(new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false));
        }
        catch (Exception e) when (e is not OperationCanceledException and not ImportException)
        {
            throw new ImportException(
                $"Yours Truly could not open '{fileName}' as a PDF. It may be damaged, protected with " +
                "a password, or a different kind of file with .pdf on the end. Try opening it in a PDF " +
                "viewer and saving or exporting it again.");
        }
    }

    // --- a table with headings ------------------------------------------------------

    private static ContactSheet? ReadTable(
        IReadOnlyList<IReadOnlyList<TextLine>> pages, double rowBreak,
        int pageCount, string fileName, string sha, CancellationToken cancellation)
    {
        HeadingRow? first = null;
        var firstPage = 0;
        for (var i = 0; i < pages.Count && first is null; i++)
        {
            first = HeadingOn(pages[i], rowBreak);
            firstPage = i;
        }
        if (first is null) return null;

        // Every page's body, under whichever heading it falls. A page after the first
        // with no heading of its own is a continuation and keeps every line; one with
        // its own heading starts below it.
        var bodies = new List<(int Page, HeadingRow Heading, List<TextLine> Lines)>();
        for (var i = firstPage; i < pages.Count; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            var own = i == firstPage ? first : HeadingOn(pages[i], rowBreak);
            var floor = own is null ? double.PositiveInfinity : own.Baseline;
            bodies.Add((i + 1, own ?? first, [.. pages[i].Where(l => l.Baseline < floor && !IsFooterText(l))]));
        }

        // Where the columns really start is read off the cells rather than the
        // headings, which may be centred over them. Done before anything is judged to
        // be furniture, because furniture is judged by the table's left edge.
        var fitted = new Dictionary<HeadingRow, HeadingRow>(ReferenceEqualityComparer.Instance);
        foreach (var (_, heading, _) in bodies)
        {
            if (fitted.ContainsKey(heading)) continue;
            var alike = bodies.Where(b => SameColumns(b.Heading, heading)).ToList();
            var rowCount = alike.Sum(b => PdfTableReader.GroupIntoRows(b.Lines, rowBreak).Count);
            fitted[heading] = Headings.FitToBody(heading, [.. alike.SelectMany(b => b.Lines)], rowCount);
        }

        var pieces = new List<Piece>();
        foreach (var (page, original, lines) in bodies)
        {
            cancellation.ThrowIfCancellationRequested();
            var heading = fitted[original];
            var body = lines.Where(l => !IsFurniture(l, heading)).ToList();
            var groups = PdfTableReader.GroupIntoRows(body, rowBreak);
            for (var g = 0; g < groups.Count; g++)
            {
                var group = groups[g];
                var cells = Enumerable.Range(0, heading.Layout.Count)
                    .Select(c => heading.Layout.Cell(group, c))
                    .ToList();
                var row = new SheetRow(cells, page);
                if (row.IsEmpty || !row.Text.Any(char.IsLetterOrDigit)) continue;

                // A page number on a line of its own, at the top or the bottom of the
                // page, is the page's and not the nearest person's — appended to them
                // it breaks their phone number.
                if ((g == 0 || g == groups.Count - 1) && PageMark.IsMatch(ContactPatterns.Clip(row.Text)))
                    continue;

                pieces.Add(new Piece(row, group[0].Baseline, group[^1].Baseline));
            }
        }

        var rows = Stitch(pieces);

        // A reader must be able to fail. A heading row with nothing under it — or with
        // rows that mostly carry neither a name nor a way of reaching anybody — is not
        // a table of people, whatever its headings say. The readers below get their
        // turn, rather than an empty import that would mark the whole list as gone.
        return LooksLikePeople(rows) ? new ContactSheet(first.Headings, rows, pageCount, fileName, sha) : null;
    }

    /// <summary>True when there are rows and at least half of them carry a name or a
    /// way of reaching somebody.</summary>
    internal static bool LooksLikePeople(IReadOnlyList<SheetRow> rows)
    {
        if (rows.Count == 0) return false;
        var plausible = rows.Count(r =>
            r.Cells.Any(CarriesContact) || r.Cells.Any(c => PersonName.LeadingName(c) is not null));
        return plausible * 2 >= rows.Count;
    }

    private static HeadingRow? HeadingOn(IReadOnlyList<TextLine> lines, double rowBreak)
    {
        foreach (var group in PdfTableReader.GroupIntoRows(lines, rowBreak))
            if (Headings.Detect(group) is { } heading)
                return heading;
        return null;
    }

    private static bool SameColumns(HeadingRow a, HeadingRow b) =>
        ReferenceEquals(a, b)
        || (a.Layout.Count == b.Layout.Count
            && a.Layout.Positions.Zip(b.Layout.Positions)
                .All(p => Math.Abs(p.First - p.Second) <= Measures.CellSlack));

    /// <summary>A value that is a way of reaching somebody: an address, or a number —
    /// including the seven-digit local numbers some reports print.</summary>
    private static bool CarriesContact(string cell) =>
        ContactPatterns.HasEmail(cell) || ContactPatterns.HasPhone(cell)
        || (cell.Count(char.IsDigit) >= 7 && ContactPatterns.IsPhoneShaped(cell));

    /// <summary>A line belonging to the page rather than to a person.
    ///
    /// The strong rule is position: every cell of the first column is left-aligned on
    /// that column, so a line starting to the left of it is not in the table. That is
    /// what a report's footer looks like — a date at the very edge of the page, a
    /// copyright notice, a page number — and it catches them without anybody having to
    /// list the wording, which changes with the report and with the year.
    ///
    /// What makes it furniture is that it runs on <em>into</em> the table, ignoring the
    /// column edge. Something that stops short of the edge is a column of its own with
    /// no heading — one export prints a <c>*</c> beside every name — and taking that for
    /// a footer threw away 416 people of 424. Its contents fall outside every column,
    /// so keeping the line costs nothing.
    ///
    /// The edge is the one the cells start on (<see cref="Headings.FitToBody"/>), not
    /// where the heading starts: over a centred heading every body line starts left of
    /// the heading, and judging by the heading threw the whole table away.</summary>
    private static bool IsFurniture(TextLine line, HeadingRow heading)
    {
        var words = line.Words();
        if (words.Count == 0) return true;

        var edge = heading.Layout.Left - Measures.CellSlack;
        if (words[0].X < edge)
        {
            var gap = Math.Max(1.0, line.TextSize) * Measures.PhraseSpace;
            if (line.Runs(gap).Any(r => r.X < edge && r.End >= edge)) return true;
        }

        return IsFooterText(line);
    }

    /// <summary>A line that says something about the page or the report rather than
    /// about anybody — "Page 2 of 9", "Count: 427", a bare link — wherever it starts.</summary>
    private static bool IsFooterText(TextLine line)
    {
        var text = ContactPatterns.Clip(line.Text);
        return PageNumber.IsMatch(text) || RowCount.IsMatch(text) || BareLink.IsMatch(text);
    }

    private static readonly Regex PageNumber =
        new(@"^page\s+\d+(\s+of\s+\d+)?$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static readonly Regex RowCount =
        new(@"^(count|total|records|rows)\s*:?\s*\d+$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    private static readonly Regex BareLink =
        new(@"^\S*://\S*$|^www\.\S+$", RegexOptions.NonBacktracking);

    /// <summary>A page number printed bare: "3", "- 3 -", "3 / 9", "3 of 9". Only
    /// believed of a row group at the very top or bottom of a page — a lone number in
    /// the middle of a table is somebody's age.</summary>
    private static readonly Regex PageMark = new(
        @"^(page\s+)?(-\s*)?\d{1,4}(\s*-)?(\s*(/|of)\s*\d{1,4})?$",
        RegexOptions.IgnoreCase | RegexOptions.NonBacktracking);

    // --- putting split rows back together ---------------------------------------------

    /// <summary>One row group as read, with where it sat on its page, before deciding
    /// whether it is a person or a piece of the one above or below it.</summary>
    private sealed record Piece(SheetRow Row, double Top, double Bottom)
    {
        public bool HasContact => Row.Cells.Any(CarriesContact);
    }

    /// <summary>How much closer than the usual gap between rows a piece has to sit to
    /// its neighbour to be taken as part of it.</summary>
    private const double Closer = 0.8;

    /// <summary>Re-joins a person split across two row groups. A long cell can push a
    /// row's wrapped lines far enough apart to read as a break, leaving a piece behind
    /// that belongs to the row above it — or, when the break falls above the middle of
    /// the row, to the row below.
    ///
    /// This used to stitch any row whose name cell was empty, or lacked a comma in a
    /// surname-first file, into the row above, wherever it sat. That merged real
    /// people — "Cher" in a file of "Surname, Given"s; somebody with an address and no
    /// name, who should be counted as unnamed rather than quietly appended to a
    /// neighbour; the page number under the last row — and it hung on which column the
    /// headings suggested was the name, before the user had said.
    ///
    /// A piece is now joined to a neighbour only when all three hold: it carries no
    /// address or number of its own, since a way of reaching somebody is somebody; it
    /// sits clearly closer to that neighbour than rows on this file usually sit to each
    /// other; and none of its text lands in a column where the neighbour already holds a
    /// whole address or number. Which column is the name does not come into it.</summary>
    private static IReadOnlyList<SheetRow> Stitch(IReadOnlyList<Piece> pieces)
    {
        var typical = Measures.Median(
            pieces.Zip(pieces.Skip(1))
                .Where(p => p.First.Row.Page == p.Second.Row.Page)
                .Select(p => p.First.Bottom - p.Second.Top),
            double.PositiveInfinity);
        var close = typical * Closer;

        static double Gap(Piece upper, Piece lower) =>
            upper.Row.Page == lower.Row.Page ? upper.Bottom - lower.Top : double.PositiveInfinity;

        var stitched = new List<Piece>();
        Piece? carried = null;
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (carried is not null)
            {
                piece = Join(carried, piece);
                carried = null;
            }

            if (!piece.HasContact)
            {
                var above = stitched.Count > 0 ? stitched[^1] : null;
                var below = i + 1 < pieces.Count ? pieces[i + 1] : null;
                var up = above is null ? double.PositiveInfinity : Gap(above, piece);
                var down = below is null ? double.PositiveInfinity : Gap(piece, below);

                if (above is not null && up < close && up <= down && !Conflicts(piece, above))
                {
                    stitched[^1] = Join(above, piece);
                    continue;
                }
                if (below is not null && down < close && !Conflicts(piece, below))
                {
                    carried = piece;
                    continue;
                }
            }
            stitched.Add(piece);
        }
        if (carried is not null) stitched.Add(carried);

        return [.. stitched.Select(p => p.Row)];
    }

    /// <summary>True when the piece has text in a column where the row it would join
    /// already holds a whole address or number, which nothing continues.</summary>
    private static bool Conflicts(Piece piece, Piece into)
    {
        for (var i = 0; i < piece.Row.Cells.Count; i++)
        {
            if (piece.Row.Cells[i].Length == 0) continue;
            var there = into.Row.Cell(i);
            if (ContactPatterns.IsEmail(there) || ContactPatterns.HasPhone(there)) return true;
        }
        return false;
    }

    /// <summary>Two pieces as one row, the upper one's text first.</summary>
    private static Piece Join(Piece upper, Piece lower) => new(
        upper.Row with
        {
            Cells = [.. Enumerable.Range(0, Math.Max(upper.Row.Cells.Count, lower.Row.Cells.Count))
                .Select(i => Merge(upper.Row.Cell(i), lower.Row.Cell(i)))],
        },
        upper.Top, lower.Bottom);

    private static string Merge(string a, string b) =>
        a.Length == 0 ? b : b.Length == 0 ? a : $"{a} {b}";

    /// <summary>True when this file writes names surname-first. Decided from the file
    /// rather than assumed, and only when there is enough of it to decide from.</summary>
    internal static bool CommaNames(IReadOnlyList<SheetRow> rows, int nameColumn = 0)
    {
        var named = rows.Select(r => r.Cell(nameColumn)).Where(n => n.Length > 0).ToList();
        if (named.Count == 0) return false;
        return named.Count(n => n.Contains(',', StringComparison.Ordinal)) * 5 >= named.Count * 3;
    }

    // --- a printed directory rather than a table --------------------------------------

    private static ContactSheet? ReadDirectory(
        IReadOnlyList<IReadOnlyList<TextLine>> pages, int pageCount, string fileName, string sha,
        CancellationToken cancellation)
    {
        var rows = RecordBlockReader.Read(pages, cancellation);
        return rows is null
            ? null
            : new ContactSheet(["Name", "Email", "Phone"], rows, pageCount, fileName, sha)
            {
                Shape = SheetShape.Directory,
            };
    }

    // --- no headings: repeated records ------------------------------------------------

    /// <summary>The last resort, and the one that makes "anything with names, e-mails
    /// and phone numbers" true.
    ///
    /// This used to be a line-by-line hunt, and it was the worst thing in the importer:
    /// it never failed, so it silently swallowed every file the readers above it could
    /// not manage, and imported whatever fell out — five people from a file holding
    /// fifteen, names like "COMLINK MESSAGE ADDRESS" — behind a green Import button.
    /// <see cref="RecordReader"/> finds the records instead of the lines, and returns
    /// null rather than guessing.</summary>
    private static ContactSheet? ReadAnchored(
        IReadOnlyList<IReadOnlyList<TextLine>> pages, int pageCount, string fileName, string sha,
        CancellationToken cancellation)
    {
        var rows = RecordReader.Read(pages, cancellation);
        return rows is null
            ? null
            : new ContactSheet(["Name", "Email", "Phone"], rows, pageCount, fileName, sha)
            {
                Shape = SheetShape.Records,
            };
    }
}
