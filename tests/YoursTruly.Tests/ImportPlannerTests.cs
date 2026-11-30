using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

public sealed class ImportPlannerTests
{
    private static NormalizedPerson Incoming(
        string last, string first,
        string? email = null, string? phone = null, int month = 3, int day = 4,
        int? age = 40, params string[] groups) =>
        new(last, first, $"{last}, {first}", age, month, day,
            email, phone, phone is null ? null : "+14355550100", false, groups);

    private static ExistingPerson Existing(
        string last, string first,
        string? email = null, string? phone = null, bool active = true, int month = 3, int day = 4,
        int? age = 40) =>
        new(Guid.NewGuid(), last, first, month, day, age, email, phone, active);

    /// <summary>A mapping over columns with these fields in them, which is all the
    /// planner ever asks of one: which fields the file is being imported for.</summary>
    private static ImportMapping Carrying(params ImportField[] fields) =>
        new([.. fields.Select((f, i) => new ColumnMapping(i, f.Label(), f))]);

    private static readonly ImportMapping Everything = Carrying(
        ImportField.Name, ImportField.Email, ImportField.Phone,
        ImportField.Age, ImportField.Birthday, ImportField.Groups);

    private static readonly ImportMapping NoAges = Carrying(
        ImportField.Name, ImportField.Email, ImportField.Phone, ImportField.Birthday);

    [Fact]
    public void A_file_with_no_age_column_does_not_clear_the_ages_on_record()
    {
        var existing = Existing("Ashby", "Miriam", age: 86);
        var incoming = Incoming("Ashby", "Miriam", age: null);

        var plan = ImportPlanner.Plan([incoming], [existing], NoAges);

        Assert.Empty(plan.Updated);
        Assert.Equal(1, plan.Unchanged);
    }

    [Fact]
    public void A_file_that_does_have_an_age_column_clears_one_it_leaves_blank()
    {
        // The field was reported, and reported as empty. That is a change.
        var existing = Existing("Ashby", "Miriam", age: 86);
        var incoming = Incoming("Ashby", "Miriam", age: null);

        var plan = ImportPlanner.Plan([incoming], [existing], Everything);

        var change = Assert.Single(Assert.Single(plan.Updated).Changes);
        Assert.Equal("Age", change.Field);
        Assert.Null(change.To);
    }

    [Fact]
    public void A_cell_nobody_could_read_does_not_clear_what_is_on_record()
    {
        var existing = Existing("Ashby", "Miriam", email: "m@example.com", age: 86);
        var incoming = Incoming("Ashby", "Miriam", age: null) with
        {
            BirthMonth = null, BirthDay = null,
            Unreadable = new HashSet<ImportField> { ImportField.Email, ImportField.Birthday, ImportField.Age },
        };

        var plan = ImportPlanner.Plan([incoming], [existing], Everything);

        Assert.Empty(plan.Updated);
        Assert.Equal(1, plan.Unchanged);
        Assert.Equal(1, plan.Unreadable[ImportField.Birthday]);
    }

    [Fact]
    public void A_file_still_updates_the_fields_it_does_carry()
    {
        var existing = Existing("Ashby", "Miriam", age: 86, phone: "(435) 555-0142");
        var incoming = Incoming("Ashby", "Miriam", age: null, phone: "(435) 555-0199");

        var plan = ImportPlanner.Plan([incoming], [existing], NoAges);

        var change = Assert.Single(Assert.Single(plan.Updated).Changes);
        Assert.Equal("Phone", change.Field);
    }

    [Fact]
    public void Adds_someone_who_was_not_there_before()
    {
        var plan = ImportPlanner.Plan([Incoming("Ashby", "Miriam")], [], Everything);
        Assert.Single(plan.Added);
        Assert.Empty(plan.Updated);
        Assert.Empty(plan.Deactivated);
    }

    [Fact]
    public void Reports_the_fields_that_changed_and_nothing_else()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Winslade", "Verity", phone: "(435) 555-0199")],
            [Existing("Winslade", "Verity", phone: "(435) 555-0142")], Everything);

        var update = Assert.Single(plan.Updated);
        var change = Assert.Single(update.Changes);
        Assert.Equal("Phone", change.Field);
        Assert.Equal("(435) 555-0142", change.From);
        Assert.Equal("(435) 555-0199", change.To);
    }

    [Fact]
    public void Counts_an_unchanged_person_as_unchanged()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Quilley", "Barnaby", email: "r@example.com")],
            [Existing("Quilley", "Barnaby", email: "r@example.com")], Everything);

        Assert.Equal(1, plan.Unchanged);
        Assert.Empty(plan.Updated);
    }

    [Fact]
    public void Deactivates_someone_the_file_no_longer_lists()
    {
        var plan = ImportPlanner.Plan([], [Existing("Peacock", "Alvin")], Everything);
        Assert.Single(plan.Deactivated);
        Assert.Empty(plan.Added);
    }

    [Fact]
    public void Leaves_everyone_alone_when_the_file_is_not_the_whole_list()
    {
        // Adding a second list to the same file — a committee on top of a roster —
        // must not mark the roster as having left. The import screen asks.
        var plan = ImportPlanner.Plan(
            [Incoming("Ashby", "Miriam")],
            [Existing("Peacock", "Alvin")], Everything, deactivateMissing: false);

        Assert.Empty(plan.Deactivated);
        Assert.Single(plan.Added);
    }

    [Fact]
    public void Brings_back_someone_who_reappears_rather_than_adding_them_twice()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Peacock", "Alvin")],
            [Existing("Peacock", "Alvin", active: false)], Everything);

        Assert.Single(plan.Reactivated);
        Assert.Empty(plan.Added);
        Assert.Empty(plan.Deactivated);
    }

    [Fact]
    public void Matches_on_the_name_when_a_birthday_gets_filled_in()
    {
        var incoming = Incoming("Tuttle", "Marvin", month: 5, day: 14);
        var existing = new ExistingPerson(
            Guid.NewGuid(), "Tuttle", "Marvin", null, null, 40, null, null, true);

        var plan = ImportPlanner.Plan([incoming], [existing], Everything);

        Assert.Empty(plan.Added);
        Assert.Equal("Birthday", Assert.Single(Assert.Single(plan.Updated).Changes).Field);
    }

    [Fact]
    public void Tells_two_people_of_the_same_name_apart_by_birthday()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Denholm", "John", month: 1, day: 12), Incoming("Denholm", "John", month: 9, day: 3)],
            [Existing("Denholm", "John", month: 1, day: 12), Existing("Denholm", "John", month: 9, day: 3)],
            Everything);

        Assert.Equal(2, plan.Unchanged);
        Assert.Empty(plan.Added);
        Assert.Empty(plan.Deactivated);
    }

    [Fact]
    public void Names_every_group_the_file_would_make()
    {
        var plan = ImportPlanner.Plan(
        [
            Incoming("Ashgrove", "Adelaide", groups: "U12 Blue"),
            Incoming("Quilley", "Barnaby", groups: "U12 Blue"),
            Incoming("Winslade", "Verity", groups: "U14 Red"),
        ], [], Everything);

        Assert.Equal(["U12 Blue", "U14 Red"], plan.Groups);
    }

    // ---- people of the same name ------------------------------------------------------

    private static ExistingPerson Undated(string last, string first, string? email = null) =>
        new(Guid.NewGuid(), last, first, null, null, null, email, null, true);

    [Fact]
    public void The_order_of_the_file_does_not_decide_who_is_who()
    {
        var older = Existing("Denholm", "John", email: "john.a@example.com", month: 1, day: 12);
        var younger = Existing("Denholm", "John", email: "john.b@example.com", month: 9, day: 3);
        var a = Incoming("Denholm", "John", email: "new.a@example.com", month: 1, day: 12);
        var b = Incoming("Denholm", "John", email: "new.b@example.com", month: 9, day: 3);

        var one = ImportPlanner.Plan([a, b], [older, younger], Everything);
        var other = ImportPlanner.Plan([b, a], [younger, older], Everything);

        static Dictionary<Guid, string?> Who(ImportPlan plan) =>
            plan.Updated.ToDictionary(u => u.Existing.Id, u => u.Incoming.Email);

        Assert.Equal("new.a@example.com", Who(one)[older.Id]);
        Assert.Equal(Who(one), Who(other));
    }

    [Fact]
    public void Two_of_a_name_nothing_tells_apart_are_shown_rather_than_guessed()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Smith", "John", email: "j1@example.com", month: 1, day: 1),
             Incoming("Smith", "John", email: "j2@example.com", month: 2, day: 2)],
            [Undated("Smith", "John"), Undated("Smith", "John")], Everything);

        var ambiguous = Assert.Single(plan.Ambiguous);
        Assert.Equal(2, ambiguous.Incoming.Count);
        Assert.Equal(2, ambiguous.Existing.Count);
        Assert.Empty(plan.Added);
        Assert.Empty(plan.Updated);
        Assert.Empty(plan.Deactivated);
        Assert.Equal(2, plan.TotalInFile);
    }

    [Fact]
    public void One_of_a_name_on_each_side_is_the_same_person_whatever_else_changed()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Smith", "John", email: "new@example.com", month: 5, day: 6)],
            [Existing("Smith", "John", email: "old@example.com", month: 7, day: 8)], Everything);

        Assert.Single(plan.Updated);
        Assert.Empty(plan.Ambiguous);
    }

    [Fact]
    public void Somebody_listed_twice_in_the_file_is_one_person_in_both_groups()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Ashby", "Miriam", email: "m@example.com", groups: "U12 Blue"),
             Incoming("Quilley", "Barnaby"),
             Incoming("ASHBY", "Miriam", email: "M@example.com", groups: "Choir")],
            [], Everything);

        Assert.Equal(2, plan.Added.Count);
        Assert.Equal(["U12 Blue", "Choir"], plan.Added[0].Groups);
        Assert.Equal(1, plan.MergedRows);
    }

    [Theory]
    [InlineData("O'Brien", "Niamh", "O’Brien", "Niamh")]
    [InlineData("Ashby", "Zoë", "Ashby", "Zoe")]
    [InlineData("Ashby", "Mary  Ann", "Ashby", "Mary Ann")]
    [InlineData("Smith-Jones", "Ann", "Smith–Jones", "ann")]
    public void A_name_typed_differently_is_still_the_same_person(
        string lastBefore, string firstBefore, string lastNow, string firstNow)
    {
        var plan = ImportPlanner.Plan(
            [Incoming(lastNow, firstNow)], [Existing(lastBefore, firstBefore)], NoAges);

        Assert.Equal(1, plan.Unchanged);
        Assert.Empty(plan.Added);
    }

    [Fact]
    public void Somebody_new_sharing_an_address_with_somebody_gone_is_offered_as_a_rename()
    {
        var before = Existing("Ashby", "Miriam", email: "miriam@example.com");
        var plan = ImportPlanner.Plan(
            [Incoming("Peacock", "Miriam", email: "miriam@example.com")], [before], Everything);

        var rename = Assert.Single(plan.PossiblyRenamed);
        Assert.Equal(before.Id, rename.Existing.Id);
        Assert.Equal("Peacock", rename.Incoming.LastName);
        Assert.Equal("e-mail address", rename.Shared);

        // A hint, not a decision: the plan still does what it would have done.
        Assert.Single(plan.Added);
        Assert.Single(plan.Deactivated);
    }

    [Fact]
    public void A_number_printed_with_different_punctuation_is_not_a_change()
    {
        var plan = ImportPlanner.Plan(
            [Incoming("Winslade", "Verity", phone: "(435) 555-0142")],
            [Existing("Winslade", "Verity", phone: "435-555-0142")], Everything);

        Assert.Empty(plan.Updated);
        Assert.Equal(1, plan.Unchanged);
    }

    [Fact]
    public void Unchanged_people_are_carried_so_the_import_can_still_write_to_them()
    {
        var existing = Existing("Quilley", "Barnaby");
        var plan = ImportPlanner.Plan([Incoming("Quilley", "Barnaby", groups: "Choir")], [existing], Everything);

        var same = Assert.Single(plan.UnchangedPeople);
        Assert.Equal(existing.Id, same.Existing.Id);
        Assert.Equal(["Choir"], same.Incoming.Groups);
    }

    // ---- a file that would empty the list -----------------------------------------------

    private static IReadOnlyList<ExistingPerson> Team(int count) =>
        [.. Enumerable.Range(0, count).Select(i => Existing($"Member{i}", "Someone"))];

    [Fact]
    public void A_file_with_hardly_anybody_from_the_list_in_it_needs_confirming()
    {
        var team = Team(10);

        Assert.True(ImportPlanner.Plan([Incoming("Member0", "Someone")], team, NoAges).WouldDeactivateMostOfTheList);
        Assert.True(ImportPlanner.Plan([], team, NoAges).WouldDeactivateMostOfTheList);

        var half = team.Take(5).Select(e => Incoming(e.LastName, e.FirstName)).ToList();
        Assert.False(ImportPlanner.Plan(half, team, NoAges).WouldDeactivateMostOfTheList);
        Assert.False(ImportPlanner.Plan([], team, NoAges, deactivateMissing: false).WouldDeactivateMostOfTheList);
        Assert.Equal(10, ImportPlanner.Plan([], team, NoAges).ListedBefore);
    }

    [Fact]
    public void Somebody_added_by_hand_is_never_deactivated_by_a_file_that_omits_them()
    {
        var byHand = Existing("Peacock", "Alvin") with { AddedByHand = true };

        var plan = ImportPlanner.Plan([Incoming("Ashby", "Miriam")], [byHand], Everything);

        Assert.Empty(plan.Deactivated);
    }
}
