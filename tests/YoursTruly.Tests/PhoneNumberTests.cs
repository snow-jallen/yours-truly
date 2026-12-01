using YoursTruly.Core.Domain;
using YoursTruly.Core.Import;

namespace YoursTruly.Tests;

public sealed class PhoneNumberTests
{
    [Theory]
    [InlineData("(435) 555-0142", "+14355550142")]
    [InlineData("435.555.0142", "+14355550142")]
    [InlineData("1 (435) 555-0142", "+14355550142")]
    [InlineData("+1 (435) 555-0142", "+14355550142")]
    public void A_North_American_number_is_read_however_it_is_punctuated(string printed, string e164)
    {
        Assert.Equal(new PhoneNumber(e164, false), PhoneNumber.Parse(printed));
    }

    [Theory]
    // Numbers from the ranges Ofcom and ACMA set aside for fiction, so none of them
    // belongs to anybody.
    [InlineData("+61 491 570 156", "+61491570156")]
    [InlineData("+44 20 7946 0958", "+442079460958")]
    // Ten digits after the plus that, with the plus thrown away, are shaped exactly
    // like a North American number: area code 614, exchange 915. Cut short from the
    // fictional Australian range so it cannot be anybody's number either way.
    [InlineData("+61 491 570 15", "+6149157015")]
    [InlineData("+447700900123", "+447700900123")]
    [InlineData("+44 7700 900123", "+447700900123")]
    public void A_number_written_with_its_country_code_is_kept_as_that_country(string printed, string e164)
    {
        // Throwing away the plus used to turn these into somebody else's number in
        // North America, or into no number at all.
        Assert.Equal(e164, PhoneNumber.Parse(printed)?.E164);
    }

    [Theory]
    [InlineData("+44 (0)20 7946 0958", "+442079460958")]
    [InlineData("+44 (0) 7700 900123", "+447700900123")]
    [InlineData("+61 (0)491 570 156", "+61491570156")]
    public void The_trunk_zero_printed_in_brackets_after_a_country_code_is_not_dialled(string printed, string e164)
    {
        // "(0)" is what you dial from inside the country and must be left out from
        // outside it; kept, it makes a number that does not exist.
        Assert.Equal(e164, PhoneNumber.Parse(printed)?.E164);
    }

    [Theory]
    [InlineData("555-0100 x123", "435")]
    [InlineData("(435) 555-0100 ext. 12", null)]
    [InlineData("435-555-0100 extension 7", null)]
    [InlineData("435-555-0100x9", null)]
    public void An_extension_is_not_part_of_what_is_dialled(string printed, string? areaCode)
    {
        Assert.Equal("+14355550100", PhoneNumber.Parse(printed, areaCode)?.E164);
    }

    [Theory]
    [InlineData("0491 570 156")]       // an Australian mobile, written the local way (ACMA's fictional range)
    [InlineData("135-555-0100")]       // area codes do not start with 1
    [InlineData("4351550100")]         // nor do exchanges
    [InlineData("+1 135 555 0100")]
    [InlineData("+123")]
    [InlineData("call the house")]
    [InlineData("")]
    [InlineData("435-555-0100 / 435-555-0101")]
    public void Anything_else_is_unreadable_rather_than_guessed(string printed)
    {
        Assert.Null(PhoneNumber.Parse(printed));
    }

    [Fact]
    public void Seven_digits_are_unreadable_when_no_area_code_is_known()
    {
        Assert.Null(PhoneNumber.Parse("555-0100"));
        Assert.Null(PhoneNumber.Parse("555-0100", ""));
        Assert.Null(PhoneNumber.Parse("555-0100", "43"));
    }

    [Fact]
    public void Seven_digits_take_the_area_code_given_and_say_it_was_assumed()
    {
        Assert.Equal(new PhoneNumber("+12085550100", true), PhoneNumber.Parse("555-0100", "208"));
    }

    [Fact]
    public void The_same_number_printed_two_ways_has_one_key()
    {
        Assert.Equal(PhoneNumber.Key("(435) 555-0100"), PhoneNumber.Key("435.555.0100"));
        Assert.Equal(PhoneNumber.Key("555-0100"), PhoneNumber.Key("555 0100"));
        Assert.NotEqual(PhoneNumber.Key("555-0100"), PhoneNumber.Key("555-0101"));
    }

    [Fact]
    public void The_importer_reads_numbers_the_same_way()
    {
        var (raw, e164, assumed) = Normalizer.ParsePhone("+61 491 570 156");
        Assert.Equal("+61 491 570 156", raw);
        Assert.Equal("+61491570156", e164);
        Assert.False(assumed);

        Assert.Null(Normalizer.ParsePhone("0491 570 156").E164);
    }

    [Fact]
    public void A_number_from_elsewhere_is_shown_as_written_and_a_local_one_tidied()
    {
        Assert.Equal("+61491570156", PhoneFormat.ForDisplay("+61491570156"));
        Assert.Equal("(435) 555-0100", PhoneFormat.ForDisplay("+1 435 555 0100"));
        Assert.Equal("0491 570 156", PhoneFormat.ForDisplay("0491 570 156"));
    }
}
