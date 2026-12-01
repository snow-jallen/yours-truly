using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

/// <summary>Telling a name from everything else printed beside it, which is the one
/// piece of a record that has no syntax to recognise it by. See
/// <see cref="PersonName"/>.</summary>
public sealed class PersonNameTests
{
    [Theory]
    [InlineData("Luke Skywalker", "Luke Skywalker")]
    [InlineData("Obi-Wan Kenobi", "Obi-Wan Kenobi")]
    [InlineData("Ashgrove, Adelaide", "Ashgrove, Adelaide")]
    public void Reads_a_name_as_the_file_wrote_it(string text, string expected) =>
        Assert.Equal(expected, PersonName.LeadingName(text));

    [Theory]
    // Names as the world writes them, not only as one report did.
    [InlineData("J. Smith", "J. Smith")]
    [InlineData("J.R. Tolkien", "J.R. Tolkien")]
    [InlineData("Ludwig van Beethoven", "Ludwig van Beethoven")]
    [InlineData("Maria de la Cruz", "Maria de la Cruz")]
    [InlineData("Omar al-Rashid", "Omar al-Rashid")]
    [InlineData("Siobhán O’Connor", "Siobhán O’Connor")]
    [InlineData("Дмитрий Иванов", "Дмитрий Иванов")]
    [InlineData("山田 太郎", "山田 太郎")]
    [InlineData("Nguyễn Văn An", "Nguyễn Văn An")]
    public void Reads_names_from_anywhere(string text, string expected) =>
        Assert.Equal(expected, PersonName.LeadingName(text));

    [Theory]
    // A particle with no name after it is not part of the name, and initials on their
    // own are a list marker as often as a person.
    [InlineData("Ludwig van 0042", "Ludwig")]
    [InlineData("J. 555-0101", null)]
    [InlineData("de Silva", null)]
    [InlineData("COMLINK ADDRESS de LUXE", null)]
    public void Does_not_take_a_particle_or_an_initial_on_its_own(string text, string? expected) =>
        Assert.Equal(expected, PersonName.LeadingName(text));

    [Theory]
    [InlineData("Rowan & Marisol Ashgrove", "Rowan Ashgrove|Marisol Ashgrove")]
    [InlineData("Ashgrove, Rowan and Marisol", "Ashgrove, Rowan|Ashgrove, Marisol")]
    [InlineData("Rowan Ashgrove & Marisol Fenwick", "Rowan Ashgrove|Marisol Fenwick")]
    [InlineData("Rowan Ashgrove", "Rowan Ashgrove")]
    [InlineData("Rowan & 0042", "Rowan")]
    public void Reads_both_halves_of_a_couple(string text, string expected) =>
        Assert.Equal(expected.Split('|'), PersonName.LeadingNames(text));

    [Theory]
    // A run usually carries the name and then something else, and asking whether the
    // whole run is a name would throw every one of these away.
    [InlineData("Padme Amidala SW-011", "Padme Amidala")]
    [InlineData("Luke Skywalker Tatooine Human Pilot", "Luke Skywalker Tatooine Human")]
    [InlineData("Verity Winslade, v.winslade@example.com", "Verity Winslade")]
    [InlineData("Han Solo (435) 555-0101", "Han Solo")]
    public void Takes_the_name_off_the_front_of_a_longer_run(string text, string expected) =>
        Assert.Equal(expected, PersonName.LeadingName(text));

    [Theory]
    // The things a page prints that are not people. All of them were imported as
    // people by the reader this replaced.
    [InlineData("COMLINK MESSAGE ADDRESS")]
    [InlineData("SPECIES=HUMAN")]
    [InlineData("435-555-0101")]
    [InlineData("luke.skywalker@example.com")]
    [InlineData("")]
    [InlineData("   ")]
    public void Refuses_what_is_not_a_name(string text) =>
        Assert.Null(PersonName.LeadingName(text));
}
