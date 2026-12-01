using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace YoursTruly.Core.Import;

/// <summary>Reads a spreadsheet of people — a .csv saved from anything, a Google Form's
/// responses, an .xlsx from Excel — into the same <see cref="ContactSheet"/> a PDF
/// becomes.
///
/// A file format is not a layout. A spreadsheet already knows its rows and its
/// columns, which is everything the PDF readers work so hard to recover, so the only
/// question left is the one every reader asks: which row is the heading. It is answered
/// by the same rule — a row naming two of the things a list of people is built around
/// (a name, an e-mail address, a phone number) is the heading row — and failing that,
/// the columns are searched for addresses and numbers directly, and named for what was
/// found in them. Either way it is a guess the user sees and corrects before anything
/// is written.</summary>
public static class SpreadsheetReader
{
    /// <summary>A heading row is looked for among this many rows at the top, where a
    /// title or a note or two may sit above it.</summary>
    private const int LookForHeading = 20;

    /// <summary>The most rows read. A list of a hundred thousand people is not one person's
    /// list to message one at a time.</summary>
    public const int MostRows = 100_000;

    /// <summary>The most columns read. Excel's own limit is 16,384, which no list of people
    /// comes anywhere near.</summary>
    private const int MostColumns = 1_000;

    /// <summary>The most an .xlsx may unpack to. A zip can claim to hold far more than
    /// it weighs, and is not believed.</summary>
    private const long LargestUnpacked = 200L * 1024 * 1024;

    private static readonly string[] SpreadsheetExtensions = [".csv", ".tsv", ".txt", ".xlsx"];

    /// <summary>True for a file this reader should be given rather than the PDF readers:
    /// by its first bytes where they say (a zip is an .xlsx), else by its extension.</summary>
    public static bool Claims(ReadOnlySpan<byte> bytes, string fileName)
    {
        if (bytes.StartsWith("%PDF"u8)) return false;
        if (bytes.StartsWith("PK\u0003\u0004"u8)) return true;
        return SpreadsheetExtensions.Contains(Path.GetExtension(fileName).ToLowerInvariant());
    }

    /// <summary>The people in a spreadsheet, read from bytes already loaded.</summary>
    public static ContactSheet Read(ArraySegment<byte> bytes, string fileName, string sha, CancellationToken cancellation)
    {
        var zipped = bytes.AsSpan().StartsWith("PK\u0003\u0004"u8);
        if (!zipped && Path.GetExtension(fileName).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
            throw new ImportException(
                $"'{fileName}' says it is an Excel workbook but is not one. Open it in the program " +
                "that made it and save it again as .xlsx or as CSV.");

        var rows = zipped ? Xlsx(bytes, fileName, cancellation) : Csv(bytes, fileName, cancellation);
        return FromRows(rows, fileName, sha) ?? throw new ImportException(
            $"Yours Truly could not find any people in '{fileName}'. It looks for a heading row naming " +
            "at least two of name, email and phone — or, failing that, for columns of email addresses " +
            "or phone numbers. Check the people are on the first sheet of the file.");
    }

    // --- rows to a sheet ----------------------------------------------------------------

    /// <summary>A sheet from rows of cells, or null when there is nobody in them.</summary>
    internal static ContactSheet? FromRows(IReadOnlyList<IReadOnlyList<string>> raw, string fileName, string sha)
    {
        var rows = raw
            .Select(r => (IReadOnlyList<string>)[.. r.Take(MostColumns).Select(c => ContactPatterns.Clip(c).Trim())])
            .ToList();

        var headingAt = -1;
        for (var i = 0; i < Math.Min(LookForHeading, rows.Count) && headingAt < 0; i++)
            if (rows[i].Count(CouldBeAHeading) >= 2) headingAt = i;

        var body = rows.Skip(headingAt + 1).Where(r => r.Any(c => c.Length > 0)).ToList();
        if (body.Count == 0) return null;

        var width = Math.Max(headingAt < 0 ? 0 : rows[headingAt].Count, body.Max(r => r.Count));
        var cells = body
            .Select(r => new SheetRow([.. Enumerable.Range(0, width).Select(c => c < r.Count ? r[c] : "")], 1))
            .ToList();

        if (headingAt >= 0)
        {
            var headings = Enumerable.Range(0, width)
                .Select(c => c < rows[headingAt].Count && rows[headingAt][c].Length > 0
                    ? rows[headingAt][c]
                    : $"Column {Letters(c)}")
                .ToList();
            return ContactSheetReader.LooksLikePeople(cells)
                ? new ContactSheet(headings, cells, 1, fileName, sha)
                : null;
        }

        return Searched(cells, width, fileName, sha);
    }

    /// <summary>The same test the PDF heading row puts each phrase to: it names a
    /// person, and is not itself an address or a number.</summary>
    private static bool CouldBeAHeading(string cell) =>
        !cell.Contains('@', StringComparison.Ordinal)
        && cell.Count(char.IsDigit) <= 2
        && cell.Any(char.IsLetter)
        && FieldGuess.NamesAPerson(cell);

    /// <summary>No heading row: each column is named for what it turns out to hold —
    /// an "Email" column where most values are addresses, a "Phone" column where most
    /// are numbers, a "Name" column where most are name-shaped — and the rest by their
    /// letter. The sheet says its headings were not the file's own, so the import
    /// screen says so too.</summary>
    private static ContactSheet? Searched(List<SheetRow> rows, int width, string fileName, string sha)
    {
        int? Best(Func<string, bool> holds, ISet<int> taken)
        {
            int? best = null;
            var most = 0;
            for (var c = 0; c < width; c++)
            {
                if (taken.Contains(c)) continue;
                var values = rows.Select(r => r.Cell(c)).Where(v => v.Length > 0).ToList();
                var count = values.Count(holds);
                if (count * 2 < values.Count || count <= most) continue;
                (best, most) = (c, count);
            }
            return best;
        }

        var taken = new HashSet<int>();
        var email = Best(ContactPatterns.IsEmail, taken);
        if (email is { } e) taken.Add(e);
        var phone = Best(v => ContactPatterns.HasPhone(v) || (v.Count(char.IsDigit) >= 7 && ContactPatterns.IsPhoneShaped(v)), taken);
        if (phone is { } p) taken.Add(p);
        if (email is null && phone is null) return null;
        var name = Best(v => PersonName.LeadingName(v) is not null, taken);

        var headings = Enumerable.Range(0, width)
            .Select(c => c == email ? "Email" : c == phone ? "Phone" : c == name ? "Name" : $"Column {Letters(c)}")
            .ToList();
        return new ContactSheet(headings, rows, 1, fileName, sha) { Shape = SheetShape.Records };
    }

    /// <summary>A column's spreadsheet letter: 0 is A, 26 is AA.</summary>
    public static string Letters(int column)
    {
        var letters = "";
        for (var n = column + 1; n > 0; n = (n - 1) / 26)
            letters = (char)('A' + (n - 1) % 26) + letters;
        return letters;
    }

    // --- CSV --------------------------------------------------------------------------

    /// <summary>Rows of a delimited text file, per RFC 4180: fields in double quotes may
    /// hold the delimiter, line breaks and doubled quotes. The delimiter is whichever of
    /// comma, semicolon and tab splits the opening lines most consistently — Excel in
    /// much of Europe saves "CSV" with semicolons.</summary>
    internal static List<List<string>> Csv(ArraySegment<byte> bytes, string fileName, CancellationToken cancellation)
    {
        var text = Decode(bytes);
        var delimiter = Path.GetExtension(fileName).Equals(".tsv", StringComparison.OrdinalIgnoreCase)
            ? '\t'
            : Sniff(text);
        return ParseCsv(text, delimiter, MostRows + LookForHeading, cancellation)
            ?? throw new ImportException(
                $"'{fileName}' has more than {MostRows:N0} rows, which is more than Yours Truly can " +
                "read. If it is a list of people, try exporting it in smaller parts.");
    }

    /// <summary>The text of the file: UTF-8 or UTF-16 where a byte-order mark says so,
    /// UTF-8 where it is valid, and otherwise Latin-1, which is what an old spreadsheet
    /// saved "as CSV" on Windows usually is near enough.</summary>
    private static string Decode(ArraySegment<byte> bytes)
    {
        var span = bytes.AsSpan();
        if (span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) return Encoding.UTF8.GetString(span[3..]);
        if (span.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(span[2..]);
        if (span.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(span[2..]);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(span);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(span);
        }
    }

    private static char Sniff(string text)
    {
        var sample = text.Length > 65536 ? text[..65536] : text;
        var best = ',';
        var bestScore = -1;
        foreach (var candidate in (char[])[',', ';', '\t'])
        {
            // Only the opening rows are judged; a longer file is cut short there rather
            // than refused, or every candidate scores nothing and a comma wins by default.
            var rows = ParseCsv(sample, candidate, 50, CancellationToken.None, truncate: true) ?? [];
            if (rows.Count > 1) rows.RemoveAt(rows.Count - 1);   // the sample may cut the last row short
            var counts = rows.Where(r => r.Count > 1).Select(r => r.Count).ToList();
            if (counts.Count == 0) continue;
            var mode = counts.GroupBy(c => c).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Key).First();
            var score = mode.Count() * 1000 + mode.Key;
            if (score > bestScore) (best, bestScore) = (candidate, score);
        }
        return best;
    }

    /// <summary>The rows, or null when there are more than <paramref name="most"/> —
    /// unless <paramref name="truncate"/>, when it is the first <paramref name="most"/>.</summary>
    private static List<List<string>>? ParseCsv(
        string text, char delimiter, int most, CancellationToken cancellation, bool truncate = false)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        var any = false;

        void EndField()
        {
            row.Add(field.ToString());
            field.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') field.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { field.Append('"'); i++; }
                else quoted = false;
                continue;
            }

            if (c == '"' && field.Length == 0) { quoted = true; any = true; }
            else if (c == delimiter) { EndField(); any = true; }
            else if (c is '\r' or '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                EndField();
                rows.Add(row);
                row = [];
                any = false;
                if (rows.Count >= most && truncate) return rows;
                if (rows.Count > most) return null;
                if (rows.Count % 1000 == 0) cancellation.ThrowIfCancellationRequested();
            }
            else { field.Append(c); any = true; }
        }
        if (any || field.Length > 0)
        {
            EndField();
            rows.Add(row);
        }
        return rows.Count > most ? null : rows;
    }

    // --- XLSX -------------------------------------------------------------------------

    /// <summary>Rows of the first worksheet of an .xlsx, read straight from its zip with
    /// nothing but the framework: the shared strings, inline strings, numbers, and dates
    /// — which Excel stores as a count of days, and which come through as a date a
    /// person can read ("17 Jan 1990") rather than as 32890.</summary>
    internal static List<List<string>> Xlsx(ArraySegment<byte> bytes, string fileName, CancellationToken cancellation)
    {
        try
        {
            using var zip = new ZipArchive(
                new MemoryStream(bytes.Array!, bytes.Offset, bytes.Count, writable: false), ZipArchiveMode.Read);

            var shared = zip.GetEntry("xl/sharedStrings.xml") is { } s ? SharedStrings(s) : [];
            var dates = zip.GetEntry("xl/styles.xml") is { } st ? DateStyles(st) : [];
            var sheet = zip.GetEntry(FirstSheet(zip))
                ?? throw new ImportException(
                    $"'{fileName}' is a workbook with no worksheet in it that Yours Truly can find.");
            return Worksheet(sheet, shared, dates, fileName, cancellation);
        }
        catch (Exception e) when (e is InvalidDataException or XmlException)
        {
            throw new ImportException(
                $"Yours Truly could not open '{fileName}' as an Excel workbook. It may be damaged or " +
                "protected with a password. Open it in Excel or Google Sheets and save it again as " +
                ".xlsx or as CSV.");
        }
    }

    private static XmlReader Xml(ZipArchiveEntry entry)
    {
        if (entry.Length > LargestUnpacked)
            throw new ImportException("This workbook unpacks to more than Yours Truly can read. " +
                                      "Save the list of people on its own, as .xlsx or as CSV, and try again.");
        return XmlReader.Create(entry.Open(), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = LargestUnpacked,
            IgnoreWhitespace = false,
            CloseInput = true,
        });
    }

    /// <summary>Where the first sheet lives: workbook.xml names it, the workbook's
    /// relationships say which file it is. Failing either, the usual place.</summary>
    private static string FirstSheet(ZipArchive zip)
    {
        const string fallback = "xl/worksheets/sheet1.xml";
        string? id = null;
        if (zip.GetEntry("xl/workbook.xml") is { } workbook)
        {
            using var xml = Xml(workbook);
            while (xml.Read())
                if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "sheet")
                {
                    for (var a = 0; a < xml.AttributeCount; a++)
                    {
                        xml.MoveToAttribute(a);
                        if (xml.LocalName == "id" && xml.Prefix.Length > 0) id = xml.Value;
                    }
                    break;
                }
        }
        if (id is null || zip.GetEntry("xl/_rels/workbook.xml.rels") is not { } rels) return fallback;

        using var relations = Xml(rels);
        while (relations.Read())
            if (relations.NodeType == XmlNodeType.Element && relations.LocalName == "Relationship"
                && relations.GetAttribute("Id") == id && relations.GetAttribute("Target") is { } target)
                return target.StartsWith('/') ? target.TrimStart('/') : "xl/" + target;
        return fallback;
    }

    private static List<string> SharedStrings(ZipArchiveEntry entry)
    {
        var strings = new List<string>();
        using var xml = Xml(entry);
        var current = new StringBuilder();
        var phonetic = 0;

        // ReadElementContentAsString leaves the reader on the node after the element,
        // so the loop only advances when nothing else has.
        xml.Read();
        while (!xml.EOF)
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "t" && !xml.IsEmptyElement)
            {
                var text = xml.ReadElementContentAsString();
                if (phonetic == 0) current.Append(text);
                continue;
            }
            if (xml.NodeType == XmlNodeType.Element)
            {
                if (xml.LocalName == "si") current.Clear();
                else if (xml.LocalName == "rPh" && !xml.IsEmptyElement) phonetic++;
            }
            else if (xml.NodeType == XmlNodeType.EndElement)
            {
                if (xml.LocalName == "si") strings.Add(current.ToString());
                else if (xml.LocalName == "rPh") phonetic--;
            }
            xml.Read();
        }
        return strings;
    }

    /// <summary>The cell styles that format a number as a date. Excel's own date formats
    /// are numbered 14 to 17, 22, 27 to 36 and 50 to 58; a workbook's own are told by a
    /// day, month or year in their format code.</summary>
    private static HashSet<int> DateStyles(ZipArchiveEntry entry)
    {
        var custom = new Dictionary<int, bool>();
        var styles = new HashSet<int>();
        using var xml = Xml(entry);
        var inCellXfs = false;
        var index = 0;
        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element)
            {
                if (xml.LocalName == "numFmt"
                    && int.TryParse(xml.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var id))
                    custom[id] = LooksLikeADate(xml.GetAttribute("formatCode") ?? "");
                else if (xml.LocalName == "cellXfs" && !xml.IsEmptyElement) inCellXfs = true;
                else if (xml.LocalName == "xf" && inCellXfs)
                {
                    if (int.TryParse(xml.GetAttribute("numFmtId"), CultureInfo.InvariantCulture, out var format)
                        && (format is (>= 14 and <= 17) or 22 or (>= 27 and <= 36) or (>= 50 and <= 58)
                            || custom.GetValueOrDefault(format)))
                        styles.Add(index);
                    index++;
                }
            }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "cellXfs") inCellXfs = false;
        }
        return styles;
    }

    private static bool LooksLikeADate(string code)
    {
        var bare = new StringBuilder();
        var inQuote = false;
        var inBracket = false;
        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            if (c == '\\') { i++; continue; }
            if (c == '"') { inQuote = !inQuote; continue; }
            if (inQuote) continue;
            if (c == '[') { inBracket = true; continue; }
            if (c == ']') { inBracket = false; continue; }
            if (!inBracket) bare.Append(char.ToLowerInvariant(c));
        }
        var s = bare.ToString();
        return s.Contains('d') || s.Contains('y') || (s.Contains('m') && !s.Contains('h') && !s.Contains('s'));
    }

    private static List<List<string>> Worksheet(
        ZipArchiveEntry entry, List<string> shared, HashSet<int> dates, string fileName, CancellationToken cancellation)
    {
        var rows = new List<List<string>>();
        using var xml = Xml(entry);
        List<string>? row = null;

        while (xml.Read())
        {
            if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "row")
            {
                row = [];
                rows.Add(row);
                if (rows.Count > MostRows + LookForHeading)
                    throw new ImportException(
                        $"'{fileName}' has more than {MostRows:N0} rows, which is more than Yours Truly " +
                        "can read. If it is a list of people, try exporting it in smaller parts.");
                if (rows.Count % 1000 == 0) cancellation.ThrowIfCancellationRequested();
                if (xml.IsEmptyElement) row = null;
            }
            else if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "row") row = null;
            else if (xml.NodeType == XmlNodeType.Element && xml.LocalName == "c" && row is not null)
            {
                var column = Column(xml.GetAttribute("r")) ?? row.Count;
                var type = xml.GetAttribute("t") ?? "n";
                var style = int.TryParse(xml.GetAttribute("s"), CultureInfo.InvariantCulture, out var st) ? st : -1;
                var value = xml.IsEmptyElement ? "" : CellText(xml.ReadSubtree(), type, style, shared, dates);
                if (column >= MostColumns) continue;
                while (row.Count < column) row.Add("");
                if (row.Count == column) row.Add(value);
                else row[column] = value;
            }
        }
        return rows;
    }

    /// <summary>The zero-based column of a cell reference such as "C7", or null.</summary>
    private static int? Column(string? reference)
    {
        if (string.IsNullOrEmpty(reference)) return null;
        var n = 0;
        var letters = 0;
        foreach (var c in reference)
        {
            if (c is < 'A' or > 'Z') break;
            n = n * 26 + (c - 'A' + 1);
            if (++letters > 3) return null;
        }
        return letters == 0 ? null : n - 1;
    }

    private static string CellText(XmlReader cell, string type, int style, List<string> shared, HashSet<int> dates)
    {
        using (cell)
        {
            string? v = null;
            var inline = new StringBuilder();
            var phonetic = 0;
            cell.Read();
            while (!cell.EOF)
            {
                if (cell.NodeType == XmlNodeType.Element && !cell.IsEmptyElement)
                {
                    if (cell.LocalName == "v")
                    {
                        v = cell.ReadElementContentAsString();
                        continue;
                    }
                    if (cell.LocalName == "t")
                    {
                        var text = cell.ReadElementContentAsString();
                        if (phonetic == 0) inline.Append(text);
                        continue;
                    }
                    if (cell.LocalName == "rPh") phonetic++;
                }
                else if (cell.NodeType == XmlNodeType.EndElement && cell.LocalName == "rPh") phonetic--;
                cell.Read();
            }

            switch (type)
            {
                case "s":
                    return int.TryParse(v, CultureInfo.InvariantCulture, out var i) && i >= 0 && i < shared.Count
                        ? shared[i]
                        : "";
                case "inlineStr":
                    return inline.ToString();
                case "str":
                    return v ?? "";
                case "b":
                    return v == "1" ? "TRUE" : "FALSE";
                case "e":
                    return "";
                case "d":
                    return DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.None, out var iso)
                        ? Day(iso)
                        : v ?? "";
            }

            if (v is null) return inline.ToString();
            if (!double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return v;
            if (dates.Contains(style) && number is >= 1 and < 2958466)
                return Day(DateTime.FromOADate(number));

            // A whole number comes through without a ".0", so a phone number stored as a
            // number still reads as one.
            return decimal.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact)
                ? exact.ToString("0.##########", CultureInfo.InvariantCulture)
                : number.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>A date as a person would write it, and as the birthday reader expects.</summary>
    private static string Day(DateTime date) => date.ToString("d MMM yyyy", CultureInfo.InvariantCulture);
}
