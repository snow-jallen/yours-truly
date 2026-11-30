using System.Globalization;
using System.Text.RegularExpressions;
using YoursTruly.Core.Domain;

namespace YoursTruly.Core.Import;

/// <summary>A row of a file cleaned into the shapes the database stores.</summary>
public sealed record NormalizedPerson(
    string LastName,
    string FirstName,
    string DisplayName,
    int? Age,
    int? BirthMonth,
    int? BirthDay,
    string? Email,
    string? PhoneRaw,
    string? PhoneE164,
    bool AreaCodeAssumed,
    IReadOnlyList<string> Groups)
{
    public string SortName => $"{LastName}, {FirstName}";

    /// <summary>Whether the file gave this person a name at all. A row without one
    /// cannot be imported — there is nothing to match them on and nothing to address a
    /// message to — but it must be counted rather than quietly dropped.</summary>
    public bool IsNamed => LastName.Length > 0 || FirstName.Length > 0;

    public bool CanBeReached => Email is not null || PhoneRaw is not null;

    /// <summary>The fields whose cell had something in it that could not be read —
    /// "N/A" for an e-mail, "sometime in spring" for a birthday, a number that is not a
    /// number. Different from a blank cell, which says the value is gone: an unreadable
    /// one says nothing, so it must not clear what is on record. The import leaves these
    /// fields alone for this person and the plan counts them.</summary>
    public IReadOnlySet<ImportField> Unreadable { get; init; } = Nothing;

    /// <summary>How many further e-mail addresses the cell held after the one that was
    /// taken. A person is sent one message per channel, so one address is used and the
    /// plan says how many cells had more.</summary>
    public int OtherEmails { get; init; }

    /// <summary>Whether this row said anything — blank or not — about the field.</summary>
    public bool Said(ImportField field) => !Unreadable.Contains(field);

    private static readonly IReadOnlySet<ImportField> Nothing = new HashSet<ImportField>();
}

/// <summary>Turns what a file printed into what the app stores: a name split in two, a
/// birthday without its year, a number a service can dial.</summary>
public static partial class Normalizer
{
    /// <param name="areaCode">Supplied to a number printed with seven digits, which is
    /// then marked as assumed. Null — the usual case, since Yours Truly does not know
    /// where anybody lives — leaves those numbers unreadable rather than guessed.</param>
    public static IReadOnlyList<NormalizedPerson> Normalize(
        ContactSheet sheet, ImportMapping mapping, string? areaCode = null)
    {
        return [.. Everybody(sheet, mapping, areaCode).Where(p => p.IsNamed)];
    }

    /// <summary>Every row, named or not — what <see cref="Normalize"/> and
    /// <see cref="Unnamed"/> are both made from, for a caller that wants both without
    /// reading the file twice.</summary>
    public static IReadOnlyList<NormalizedPerson> Everybody(
        ContactSheet sheet, ImportMapping mapping, string? areaCode = null)
    {
        // "Ashgrove, Adelaide" or "Adelaide Ashgrove" — decided from the file rather
        // than assumed, and only where the whole name is in one column.
        var nameColumn = mapping.ColumnFor(ImportField.Name);
        var surnameFirst = nameColumn is int c && ContactSheetReader.CommaNames(sheet.Rows, c);

        // 03/04 is the third of April to some files and the fourth of March to others.
        // The column decides, the same way the names do: one 17/01 settles it.
        var birthdays = mapping.ColumnFor(ImportField.Birthday);
        var dayFirst = birthdays is int b && DayFirst(sheet.Rows.Select(r => r.Cell(b)));

        return [.. sheet.Rows.Select(row => Normalize(row, mapping, surnameFirst, dayFirst, areaCode))];
    }

    /// <summary>The people a file can reach but cannot name, out of what
    /// <see cref="Everybody"/> returned.</summary>
    public static int Unnamed(IEnumerable<NormalizedPerson> everybody) =>
        everybody.Count(p => !p.IsNamed && p.CanBeReached);

    /// <summary>How many people the file can reach but cannot name.
    ///
    /// These are dropped by <see cref="Normalize"/>, and the count is what stops that
    /// being a silent loss. A reader that has misread the page usually still finds the
    /// email addresses — they are unmistakable — and fails on the names, which have no
    /// syntax at all. So this number is the honest measure of a bad read, and the
    /// import screen says it out loud instead of showing a green button over half a
    /// list.</summary>
    public static int Unnamed(
        ContactSheet sheet, ImportMapping mapping, string? areaCode = null) =>
        Unnamed(Everybody(sheet, mapping, areaCode));

    private static NormalizedPerson Normalize(
        SheetRow row, ImportMapping mapping, bool surnameFirst, bool dayFirst, string? areaCode)
    {
        var (last, first, display) = ReadName(row, mapping, surnameFirst);
        var unreadable = new HashSet<ImportField>();

        // A blank cell is an answer — the value is gone — and an unreadable one is not.
        void Check(ImportField field, bool read)
        {
            if (!read && Blank(Cell(row, mapping, field)) is not null) unreadable.Add(field);
        }

        var birthdayCell = Cell(row, mapping, ImportField.Birthday);
        var (month, day) = ParseBirthday(birthdayCell, dayFirst);
        Check(ImportField.Birthday, month is not null);

        var age = ParseAge(Cell(row, mapping, ImportField.Age));
        Check(ImportField.Age, age is not null);

        var emails = ParseEmails(Cell(row, mapping, ImportField.Email));
        Check(ImportField.Email, emails.Count > 0);

        var (raw, e164, assumed) = ParsePhone(Cell(row, mapping, ImportField.Phone), areaCode);
        Check(ImportField.Phone, e164 is not null);

        return new NormalizedPerson(
            LastName: last,
            FirstName: first,
            DisplayName: display,
            Age: age,
            BirthMonth: month,
            BirthDay: day,
            Email: emails.Count > 0 ? emails[0] : null,
            PhoneRaw: raw,
            PhoneE164: e164,
            AreaCodeAssumed: assumed,
            Groups: [.. mapping.GroupColumns
                .Select(c => YoursTruly.Core.Domain.GroupName.Clean(row.Cell(c)))
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)])
        {
            Unreadable = unreadable,
            OtherEmails = Math.Max(0, emails.Count - 1),
        };
    }

    /// <summary>The surname, the given name, and the name as the file printed it.
    /// Two columns are used when the file has them; otherwise the one column is split,
    /// at the comma where there is one and at the last space where there is not.</summary>
    private static (string Last, string First, string Display) ReadName(
        SheetRow row, ImportMapping mapping, bool surnameFirst)
    {
        var separate = Blank(Cell(row, mapping, ImportField.LastName));
        var given = Blank(Cell(row, mapping, ImportField.FirstName));
        if (separate is not null || given is not null)
        {
            var last = separate ?? "";
            var first = given ?? "";
            return (last, first, first.Length > 0 && last.Length > 0 ? $"{last}, {first}" : last + first);
        }

        var whole = Cell(row, mapping, ImportField.Name).Trim();
        if (whole.Contains(',', StringComparison.Ordinal))
        {
            var parts = whole.Split(',', 2, StringSplitOptions.TrimEntries);
            return (parts[0], parts.Length > 1 ? parts[1] : "", whole);
        }

        // No comma. Where the rest of the file writes surname first, one name on its
        // own is a surname; otherwise the last word is.
        var words = whole.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 1) return (whole, "", whole);
        return surnameFirst
            ? (words[0], string.Join(' ', words.Skip(1)), whole)
            : (words[^1], string.Join(' ', words.Take(words.Length - 1)), whole);
    }

    private static string Cell(SheetRow row, ImportMapping mapping, ImportField field) =>
        mapping.ColumnFor(field) is int column ? row.Cell(column) : "";

    /// <summary>Files usually print a day and a month and no year, and the app stores
    /// only those two. A full date is read and its year thrown away.
    ///
    /// Read: "17 Jan", "17th of January 1980", "Jan 17", "January 17, 1980",
    /// "1980-01-17", "17.01.1980", and numbers with slashes or dashes — month first
    /// unless <paramref name="dayFirst"/> says the column is written the other way (see
    /// <see cref="DayFirst"/>), or the first number cannot be a month. A day the month
    /// does not have, such as 30 Feb, is not a birthday.
    ///
    /// Anything else is (null, null). The caller tells that apart from a blank cell:
    /// a blank says the birthday is gone, and an unreadable one says nothing at all,
    /// so it must not clear one already on record.</summary>
    public static (int? Month, int? Day) ParseBirthday(string? value, bool dayFirst = false)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0) return (null, null);

        if (DayThenMonthName().Match(text) is { Success: true } dm)
            return Valid(MonthNamed(dm.Groups["month"].Value), Number(dm.Groups["day"]), Year(dm));

        if (MonthNameThenDay().Match(text) is { Success: true } md)
            return Valid(MonthNamed(md.Groups["month"].Value), Number(md.Groups["day"]), Year(md));

        if (YearFirst().Match(text) is { Success: true } iso)
            return Valid(Number(iso.Groups["a"]), Number(iso.Groups["b"]), Year(iso));

        // Dots are how the countries that write the day first write a date.
        if (Dotted().Match(text) is { Success: true } dotted)
            return Valid(Number(dotted.Groups["b"]), Number(dotted.Groups["a"]), Year(dotted));

        if (Numeric().Match(text) is { Success: true } numeric)
        {
            var (a, b, year) = (Number(numeric.Groups["a"]), Number(numeric.Groups["b"]), Year(numeric));
            var first = dayFirst ? Valid(b, a, year) : Valid(a, b, year);
            return first.Month is not null ? first : dayFirst ? Valid(a, b, year) : Valid(b, a, year);
        }

        return (null, null);
    }

    /// <summary>Whether a column of numeric dates is written day first. One date whose
    /// first number cannot be a month (17/01) and none whose second cannot be (01/17)
    /// settles it; otherwise it is month first, as the United States writes it.</summary>
    public static bool DayFirst(IEnumerable<string> cells)
    {
        bool dayFirst = false, monthFirst = false;
        foreach (var cell in cells)
        {
            if (Numeric().Match(cell.Trim()) is not { Success: true } m) continue;
            var (a, b) = (Number(m.Groups["a"]), Number(m.Groups["b"]));
            if (a > 12 && b <= 12) dayFirst = true;
            if (b > 12 && a <= 12) monthFirst = true;
        }
        return dayFirst && !monthFirst;
    }

    private static (int? Month, int? Day) Valid(int month, int day, int? year)
    {
        if (month is < 1 or > 12 || day < 1) return (null, null);
        var longest = month == 2 && year is int y && !DateTime.IsLeapYear(y)
            ? 28
            : DateTime.DaysInMonth(2000, month);
        return day <= longest ? (month, day) : (null, null);
    }

    private static int Number(Group group) =>
        int.Parse(group.Value, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>A four-digit year, which is only used to tell whether 29 Feb existed.</summary>
    private static int? Year(Match match) =>
        match.Groups["year"] is { Success: true, Length: 4 } year && Number(year) is >= 1 and <= 9999 and var y
            ? y
            : null;

    /// <summary>1-12, or 0 for a word that is not a month: "Jan", "January", "Sept".</summary>
    private static int MonthNamed(string word)
    {
        var lower = word.ToLowerInvariant();
        for (var i = 0; i < MonthNames.Length; i++)
            if (lower.Length >= 3 && MonthNames[i].StartsWith(lower, StringComparison.Ordinal))
                return i + 1;
        return 0;
    }

    private static readonly string[] MonthNames =
    [
        "january", "february", "march", "april", "may", "june",
        "july", "august", "september", "october", "november", "december",
    ];

    /// <summary>An age, written as a number on its own or with "yrs" or "years" after
    /// it. Null for anything else, which the caller counts as unreadable.</summary>
    public static int? ParseAge(string? value)
    {
        var match = Age().Match((value ?? "").Trim());
        return match.Success && Number(match.Groups["age"]) is var age and <= 130 ? age : null;
    }

    /// <summary>Every e-mail address in a cell, in the order written. A
    /// cell of "N/A" or "-" or "none" has none, and neither does an address with a piece
    /// missing; the caller counts those as unreadable rather than sending to them.</summary>
    public static IReadOnlyList<string> ParseEmails(string? value) =>
        [.. EmailAddress().Matches(value ?? "")
            .Select(m => m.Value)
            .Where(a => !a.Contains("..", StringComparison.Ordinal))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>Returns the number as printed, an E.164 form when one can be built,
    /// and whether an area code had to be supplied — see <see cref="PhoneNumber"/>.</summary>
    public static (string? Raw, string? E164, bool AreaCodeAssumed) ParsePhone(
        string? value, string? areaCode = null)
    {
        var raw = Blank(value);
        if (raw is null) return (null, null, false);

        return PhoneNumber.Parse(raw, areaCode) is { } number
            ? (raw, number.E164, number.AreaCodeAssumed)
            : (raw, null, false);
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private const string YearPart = @"(?:,?\s+(?<year>\d{4}|\d{2}))?";

    [GeneratedRegex(@"^(?<day>\d{1,2})(?:st|nd|rd|th)?\s+(?:of\s+)?(?<month>[A-Za-z]{3,9})\.?" + YearPart + "$",
        RegexOptions.IgnoreCase)]
    private static partial Regex DayThenMonthName();

    [GeneratedRegex(@"^(?<month>[A-Za-z]{3,9})\.?\s+(?<day>\d{1,2})(?:st|nd|rd|th)?" + YearPart + "$",
        RegexOptions.IgnoreCase)]
    private static partial Regex MonthNameThenDay();

    [GeneratedRegex(@"^(?<year>\d{4})[-/.](?<a>\d{1,2})[-/.](?<b>\d{1,2})$")]
    private static partial Regex YearFirst();

    [GeneratedRegex(@"^(?<a>\d{1,2})\.(?<b>\d{1,2})(?:\.(?<year>\d{2}|\d{4}))?\.?$")]
    private static partial Regex Dotted();

    [GeneratedRegex(@"^(?<a>\d{1,2})[/\-](?<b>\d{1,2})(?:[/\-](?<year>\d{2}|\d{4}))?$")]
    private static partial Regex Numeric();

    [GeneratedRegex(@"^(?<age>\d{1,3})(?:\s*(?:y|yr|yrs|years?)\.?(?:\s+old)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Age();

    /// <summary>Strict enough that "N/A", "-" and "name at example dot com" are not
    /// addresses, loose enough for plus-addressing and apostrophes in the local part.</summary>
    [GeneratedRegex(@"(?<![A-Za-z0-9._%+'\-])[A-Za-z0-9_%+'\-](?:[A-Za-z0-9._%+'\-]*[A-Za-z0-9_%+'\-])?@(?:[A-Za-z0-9](?:[A-Za-z0-9\-]*[A-Za-z0-9])?\.)+[A-Za-z]{2,}(?![A-Za-z0-9\-])")]
    private static partial Regex EmailAddress();
}
