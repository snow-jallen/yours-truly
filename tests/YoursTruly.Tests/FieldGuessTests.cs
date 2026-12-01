using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>The first reading of a file's headings. Only ever a guess — the import screen
/// shows it and the user has the last word — but a bad guess is a column somebody has
/// to notice and fix, and these are the ones whole-word matching used to get wrong.</summary>
public sealed class FieldGuessTests
{
    [Theory]
    // About the team, the class or the school, not the person: offered as groups.
    [InlineData("Team Name")]
    [InlineData("School Name")]
    [InlineData("Class Name")]
    [InlineData("Coach Name")]
    [InlineData("Age Group")]
    [InlineData("Cell Group")]
    [InlineData("Member Status")]
    public void A_heading_about_a_group_is_offered_as_one(string heading)
    {
        Assert.Null(FieldGuess.For(heading));
        Assert.Equal(ImportField.Groups, FieldGuess.Default(heading));
    }

    [Theory]
    // About somebody else, or a fact that is not a name: not imported by default.
    [InlineData("Parent Name")]
    [InlineData("Guardian Name")]
    [InlineData("Emergency Contact")]
    [InlineData("Emergency Contact Phone")]
    [InlineData("Contact Preference")]
    [InlineData("Member Since")]
    [InlineData("Member ID")]
    public void A_heading_that_is_not_the_persons_name_is_not_taken_for_it(string heading) =>
        Assert.Equal(ImportField.Ignore, FieldGuess.For(heading));

    [Theory]
    [InlineData("Name", ImportField.Name)]
    [InlineData("Member", ImportField.Name)]
    [InlineData("Member Name", ImportField.Name)]
    [InlineData("Contact", ImportField.Name)]
    [InlineData("Preferred Name", ImportField.Name)]
    [InlineData("Cell", ImportField.Phone)]
    [InlineData("Cell Phone", ImportField.Phone)]
    [InlineData("Age", ImportField.Age)]
    [InlineData("Parent Email", ImportField.Email)]
    [InlineData("Contact Email", ImportField.Email)]
    public void The_plain_headings_still_mean_what_they_say(string heading, ImportField expected) =>
        Assert.Equal(expected, FieldGuess.For(heading));

    [Fact]
    public void Two_phone_columns_start_with_the_mobile_and_the_other_left_out()
    {
        var fields = FieldGuess.Guess(["Name", "Home Phone", "Mobile", "Email"]);
        Assert.Equal([ImportField.Name, ImportField.Ignore, ImportField.Phone, ImportField.Email], fields);
    }

    [Fact]
    public void A_persons_own_address_beats_a_parents()
    {
        var fields = FieldGuess.Guess(["Player", "Parent Email", "Email"]);
        Assert.Equal(ImportField.Ignore, fields[1]);
        Assert.Equal(ImportField.Email, fields[2]);
    }

    [Fact]
    public void A_parents_address_is_kept_when_it_is_the_only_one()
    {
        // On a children's roster the parent is exactly who a message goes to.
        var fields = FieldGuess.Guess(["Player", "Parent Email", "Cell", "Team"]);
        Assert.Equal(
            [ImportField.Groups, ImportField.Email, ImportField.Phone, ImportField.Groups], fields);
    }

    [Fact]
    public void The_plainer_of_two_name_headings_wins()
    {
        var fields = FieldGuess.Guess(["Name", "Preferred Name", "Email"]);
        Assert.Equal([ImportField.Name, ImportField.Ignore, ImportField.Email], fields);
    }

    [Fact]
    public void Two_group_columns_are_both_kept()
    {
        var fields = FieldGuess.Guess(["Name", "Email", "Team", "Year"]);
        Assert.Equal(ImportField.Groups, fields[2]);
        Assert.Equal(ImportField.Groups, fields[3]);
    }
}
