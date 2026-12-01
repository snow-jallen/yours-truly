using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

public sealed class ImportNotesTests
{
    private static readonly ImportPlan Empty = new([], [], [], [], [], []);

    private static NormalizedPerson Incoming(string last, string first) =>
        new(last, first, $"{last}, {first}", null, null, null, null, null, null, false, []);

    private static ExistingPerson Existing(string last, string first) =>
        new(Guid.NewGuid(), last, first, null, null, null, null, null, true);

    [Fact]
    public void A_plan_with_nothing_unusual_says_nothing()
    {
        Assert.Null(ImportNotes.Ambiguous(Empty));
        Assert.Empty(ImportNotes.PossiblyRenamed(Empty));
        Assert.Empty(ImportNotes.Unreadable(Empty));
    }

    [Fact]
    public void People_left_alone_are_counted_and_named()
    {
        var plan = Empty with
        {
            Ambiguous =
            [
                new AmbiguousMatch("Ann Smith", [Incoming("Smith", "Ann")], [Existing("Smith", "Ann"), Existing("Smith", "Ann")]),
                new AmbiguousMatch("Ben Jones", [Incoming("Jones", "Ben")], [Existing("Jones", "Ben"), Existing("Jones", "Ben")]),
            ],
        };

        Assert.Equal(
            "2 people share a name with more than one person on your list and were left alone — check them on People: Ann Smith, Ben Jones.",
            ImportNotes.Ambiguous(plan));
    }

    [Fact]
    public void A_possible_rename_says_who_and_what_they_share()
    {
        var plan = Empty with
        {
            PossiblyRenamed = [new PossibleRename(Existing("Smith", "Jane"), Incoming("Doe", "Jane"), "e-mail address")],
        };

        Assert.Equal(["Maybe the same person: Jane Smith → Jane Doe (same e-mail address)"],
            ImportNotes.PossiblyRenamed(plan));
    }

    [Fact]
    public void Unreadable_cells_are_counted_per_field_in_plain_words()
    {
        var plan = Empty with
        {
            Unreadable = new Dictionary<ImportField, int> { [ImportField.Birthday] = 3, [ImportField.Email] = 1 },
            SeveralEmails = 2,
            MergedRows = 1,
        };

        Assert.Equal(
        [
            "1 e-mail address couldn’t be read and was left as it was.",
            "3 birthdays couldn’t be read and were left as they were.",
            "2 people had more than one e-mail address in one cell; the first was used.",
            "1 row listed somebody already in the file again, and was taken as one person in each of their groups.",
        ], ImportNotes.Unreadable(plan));
    }

    [Fact]
    public void Most_of_the_list_missing_is_asked_as_a_question()
    {
        var plan = Empty with { Deactivated = [.. Enumerable.Range(0, 380).Select(_ => Existing("A", "B"))], ListedBefore = 412 };
        Assert.Equal("This file is missing 380 of the 412 people on ‘Soccer team’. Is it the whole list?",
            ImportNotes.MostOfTheListMissing(plan, "Soccer team"));
    }
}
