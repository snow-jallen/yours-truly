using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class ContactCheckTests
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a.ashgrove@example.com")]
    [InlineData("  b@mail.example.org ")]
    public void A_blank_or_plausible_address_passes(string typed) =>
        Assert.Null(ContactCheck.Email(typed));

    [Theory]
    [InlineData("a.ashgrove.example.com")]
    [InlineData("a.ashgrove@example")]
    [InlineData("a ashgrove@example.com")]
    [InlineData("@example.com")]
    public void A_mistyped_address_says_what_to_check(string typed) =>
        Assert.Equal("That doesn’t look like an e-mail address — check for a missing @ or dot.",
            ContactCheck.Email(typed));

    [Theory]
    [InlineData("", null)]
    [InlineData("(435) 555-0100", null)]
    [InlineData("555-0100", "435")]
    public void A_blank_or_readable_number_passes(string typed, string? areaCode) =>
        Assert.Null(ContactCheck.Phone(typed, areaCode));

    [Fact]
    public void Seven_digits_with_no_area_code_anywhere_says_where_to_put_one() =>
        Assert.Contains("area code into Setup", ContactCheck.Phone("555-0100", null), StringComparison.Ordinal);

    [Fact]
    public void Something_that_is_not_a_number_says_how_to_type_one() =>
        Assert.Contains("(435) 555-0100", ContactCheck.Phone("call the landline", null), StringComparison.Ordinal);
}
