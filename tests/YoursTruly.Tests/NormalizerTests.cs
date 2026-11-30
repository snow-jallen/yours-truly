using YoursTruly.Core.Domain;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

public sealed class NormalizerTests
{
    [Theory]
    [InlineData("(435) 555-0142", "+14355550142", false)]
    [InlineData("435-555-0142", "+14355550142", false)]
    [InlineData("1 (435) 555-0142", "+14355550142", false)]
    [InlineData("555-0143", "+14355550143", true)]
    public void Turns_a_printed_number_into_one_that_can_be_dialled(string printed, string expected, bool assumed)
    {
        var (raw, e164, areaCodeAssumed) = Normalizer.ParsePhone(printed, areaCode: "435");
        Assert.Equal(printed, raw);
        Assert.Equal(expected, e164);
        Assert.Equal(assumed, areaCodeAssumed);
    }

    [Fact]
    public void Seven_digits_are_not_given_an_area_code_nobody_supplied()
    {
        // There used to be one written into the code, which dialled one particular
        // state for everybody whose file left it off.
        var (raw, e164, assumed) = Normalizer.ParsePhone("555-0143");
        Assert.Equal("555-0143", raw);
        Assert.Null(e164);
        Assert.False(assumed);
    }

    [Fact]
    public void Keeps_an_unusable_number_rather_than_discarding_it()
    {
        var (raw, e164, _) = Normalizer.ParsePhone("call the house");
        Assert.Equal("call the house", raw);
        Assert.Null(e164);
    }

    [Theory]
    [InlineData("17 Jan", 1, 17)]
    [InlineData("6 May", 5, 6)]
    [InlineData("31 Dec", 12, 31)]
    public void Reads_the_day_and_month_a_file_prints(string printed, int month, int day)
    {
        Assert.Equal((month, day), Normalizer.ParseBirthday(printed));
    }

    [Theory]
    [InlineData("9 Feb 1982", 2, 9)]
    [InlineData("12 Nov 2008", 11, 12)]
    [InlineData("9 Feb 82", 2, 9)]
    public void Reads_a_full_birth_date_and_throws_the_year_away(string printed, int month, int day)
    {
        // Files print the year on some rows and not others. the app stores only the
        // day and the month, and a date it could not read at all would be stored as no
        // birthday — which, on a file that carries birthdays, clears the one already
        // on record.
        Assert.Equal((month, day), Normalizer.ParseBirthday(printed));
    }

    [Theory]
    [InlineData("")]
    [InlineData("32 Jan")]
    [InlineData("17 Xyz")]
    public void Refuses_a_birthday_it_cannot_read(string printed)
    {
        Assert.Equal((null, null), Normalizer.ParseBirthday(printed));
    }

    [Theory]
    [InlineData("3/4/1982", 3, 4)]
    [InlineData("12-25", 12, 25)]
    public void Reads_a_date_written_in_numbers_the_way_the_United_States_writes_it(
        string printed, int month, int day)
    {
        // Ambiguous with the rest of the world and unavoidable: 03/04 is two guesses,
        // and this makes the local one.
        Assert.Equal((month, day), Normalizer.ParseBirthday(printed));
    }

    [Theory]
    [InlineData("Jan 17", 1, 17)]
    [InlineData("January 17, 1980", 1, 17)]
    [InlineData("Sept 3", 9, 3)]
    [InlineData("17th of January", 1, 17)]
    [InlineData("1980-01-17", 1, 17)]
    [InlineData("17.01.1980", 1, 17)]
    [InlineData("17/01/1980", 1, 17)]
    [InlineData("29 Feb", 2, 29)]
    [InlineData("29 Feb 1980", 2, 29)]
    public void Reads_the_other_ways_a_birthday_gets_written(string printed, int month, int day)
    {
        Assert.Equal((month, day), Normalizer.ParseBirthday(printed));
    }

    [Theory]
    [InlineData("30 Feb")]
    [InlineData("31/04")]
    [InlineData("29 Feb 1981")]
    [InlineData("13/13/1980")]
    [InlineData("spring")]
    public void A_day_the_month_does_not_have_is_not_a_birthday(string printed)
    {
        Assert.Equal((null, null), Normalizer.ParseBirthday(printed));
    }

    [Fact]
    public void Which_way_round_a_numeric_date_is_comes_from_the_whole_column()
    {
        // 03/04 alone is March to the United States. In a column that also holds 17/01
        // it is the third of April.
        Assert.True(Normalizer.DayFirst(["03/04/1980", "17/01/1975", ""]));
        Assert.False(Normalizer.DayFirst(["03/04/1980", "01/17/1975"]));
        Assert.False(Normalizer.DayFirst(["03/04/1980"]));

        var sheet = new ContactSheet(["Name", "Email", "Birthday"],
        [
            new SheetRow(["Marchbank, Imogen", "i@example.com", "03/04/1980"], 1),
            new SheetRow(["Quilley, Barnaby", "b@example.com", "17/01/1975"], 1),
        ], 1, "d.pdf", new string('a', 64));
        var mapping = new ImportMapping([
            new(0, "Name", ImportField.Name), new(1, "Email", ImportField.Email),
            new(2, "Birthday", ImportField.Birthday)]);

        var imogen = Normalizer.Normalize(sheet, mapping)[0];
        Assert.Equal((4, 3), (imogen.BirthMonth, imogen.BirthDay));
    }

    [Theory]
    [InlineData("42", 42)]
    [InlineData("42 yrs", 42)]
    [InlineData("42 years old", 42)]
    [InlineData(" 7 ", 7)]
    public void Reads_an_age(string printed, int age)
    {
        Assert.Equal(age, Normalizer.ParseAge(printed));
    }

    [Theory]
    [InlineData("about forty")]
    [InlineData("-3")]
    [InlineData("400")]
    public void An_age_it_cannot_read_is_nothing(string printed)
    {
        Assert.Null(Normalizer.ParseAge(printed));
    }

    [Theory]
    [InlineData("N/A")]
    [InlineData("-")]
    [InlineData("none")]
    [InlineData("someone at example dot com")]
    [InlineData("someone@")]
    [InlineData("a..b@example.com")]
    public void Something_that_is_not_an_address_is_not_one(string printed)
    {
        Assert.Empty(Normalizer.ParseEmails(printed));
    }

    [Fact]
    public void A_cell_holding_two_addresses_gives_the_first_and_counts_the_rest()
    {
        Assert.Equal(["a@example.com", "b@example.org"], Normalizer.ParseEmails("a@example.com; b@example.org"));
        Assert.Equal(["Mixed.Case+tag@Example.com"], Normalizer.ParseEmails("<Mixed.Case+tag@Example.com>"));
    }

    [Fact]
    public void An_unreadable_cell_is_told_apart_from_a_blank_one()
    {
        var sheet = new ContactSheet(["Name", "Email", "Phone", "Age", "Birthday"],
        [
            new SheetRow(["Marchbank, Imogen", "N/A", "call the house", "about forty", "spring"], 1),
            new SheetRow(["Quilley, Barnaby", "", "", "", ""], 1),
            new SheetRow(["Winslade, Verity", "v@example.com, w@example.com", "", "", ""], 1),
        ], 1, "u.pdf", new string('a', 64));
        var mapping = new ImportMapping([
            new(0, "Name", ImportField.Name), new(1, "Email", ImportField.Email),
            new(2, "Phone", ImportField.Phone), new(3, "Age", ImportField.Age),
            new(4, "Birthday", ImportField.Birthday)]);

        var people = Normalizer.Normalize(sheet, mapping);

        Assert.Equal(
            [ImportField.Email, ImportField.Phone, ImportField.Age, ImportField.Birthday],
            people[0].Unreadable.Order());
        Assert.Null(people[0].Email);
        Assert.Empty(people[1].Unreadable);
        Assert.True(people[1].Said(ImportField.Email));
        Assert.Equal("v@example.com", people[2].Email);
        Assert.Equal(1, people[2].OtherEmails);

        var plan = ImportPlanner.Plan(people, [], mapping);
        Assert.Equal(1, plan.Unreadable[ImportField.Email]);
        Assert.Equal(1, plan.Unreadable[ImportField.Birthday]);
        Assert.Equal(1, plan.SeveralEmails);
    }

    // ---- names, which most files do not write surname-first ------------------------

    private static ContactSheet Sheet(params string[] names) =>
        new(["Name", "Email"],
            [.. names.Select((n, i) => new SheetRow([n, $"p{i}@example.com"], 1))],
            1, "names.pdf", new string('a', 64));

    private static ImportMapping Mapping => new(
        [new(0, "Name", ImportField.Name), new(1, "Email", ImportField.Email)]);

    [Fact]
    public void Splits_a_name_printed_surname_first()
    {
        var person = Normalizer.Normalize(Sheet("Marchbank, Imogen Rose"), Mapping).Single();
        Assert.Equal("Marchbank", person.LastName);
        Assert.Equal("Imogen Rose", person.FirstName);
        Assert.Equal("Marchbank, Imogen Rose", person.DisplayName);
    }

    [Fact]
    public void Splits_a_name_printed_the_way_most_of_the_world_prints_it()
    {
        var person = Normalizer.Normalize(Sheet("Imogen Rose Marchbank"), Mapping).Single();
        Assert.Equal("Marchbank", person.LastName);
        Assert.Equal("Imogen Rose", person.FirstName);
    }

    [Fact]
    public void Which_way_round_the_names_are_is_read_off_the_file_not_assumed()
    {
        // Most rows have a comma, so the one that does not is surname-first too: the
        // person with two names is "Winslade Verity", not "Verity Winslade".
        var sheet = Sheet("Marchbank, Imogen", "Quilley, Barnaby", "Winslade Verity");
        var people = Normalizer.Normalize(sheet, Mapping);

        Assert.Equal(["Marchbank", "Quilley", "Winslade"], people.Select(p => p.LastName));
        Assert.Equal("Verity", people[2].FirstName);
    }

    [Fact]
    public void Two_columns_of_name_are_used_when_a_file_has_them()
    {
        var sheet = new ContactSheet(
            ["First", "Last"], [new SheetRow(["Imogen", "Marchbank"], 1)], 1, "n.pdf", new string('a', 64));
        var mapping = new ImportMapping(
            [new(0, "First", ImportField.FirstName), new(1, "Last", ImportField.LastName)]);

        var person = Normalizer.Normalize(sheet, mapping).Single();
        Assert.Equal("Marchbank", person.LastName);
        Assert.Equal("Imogen", person.FirstName);
        Assert.Equal("Marchbank, Imogen", person.DisplayName);
    }

    [Fact]
    public void A_row_with_no_name_in_it_is_not_a_person()
    {
        Assert.Single(Normalizer.Normalize(Sheet("Marchbank, Imogen", ""), Mapping));
    }
}

public sealed class PhoneFormatTests
{
    [Theory]
    [InlineData("+14355550100", "(435) 555-0100")]
    [InlineData("14355550100", "(435) 555-0100")]
    [InlineData("4355550100", "(435) 555-0100")]
    [InlineData("435-555-0100", "(435) 555-0100")]
    [InlineData("(435) 555-0100", "(435) 555-0100")]
    public void Numbers_are_shown_the_way_people_read_them(string stored, string shown)
    {
        Assert.Equal(shown, PhoneFormat.ForDisplay(stored));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData(null, "")]
    [InlineData("+447700900123", "+447700900123")]
    [InlineData("call the house", "call the house")]
    [InlineData("555-0100", "555-0100")]
    public void Anything_else_is_left_exactly_as_it_is(string? stored, string shown)
    {
        Assert.Equal(shown, PhoneFormat.ForDisplay(stored));
    }
}
