using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class UnreachableTests
{
    private static Recipient Person(ChannelSet channels, string? email = null, string? phone = null, bool active = true) =>
        new(Guid.NewGuid(), "Ashgrove", "Adelaide", "Ashgrove, Adelaide", null, null, null,
            channels, email, phone, active);

    [Fact]
    public void Says_which_address_is_missing()
    {
        Assert.Equal("no email address", Unreachable.Short(Person(ChannelSet.Of(Channel.Email), phone: "+14355550111")));
        Assert.Equal("no phone number", Unreachable.Short(Person(ChannelSet.Of(Channel.Text), email: "a@example.com")));
        Assert.Equal("no email address or phone number",
            Unreachable.Short(Person(ChannelSet.Of(Channel.Email, Channel.Text))));
        Assert.Equal("no channel chosen", Unreachable.Short(Person(ChannelSet.None, "a@example.com")));
    }

    [Fact]
    public void Somebody_who_fell_out_of_the_list_is_no_longer_listed()
    {
        var gone = Person(ChannelSet.Of(Channel.Email), "a@example.com", active: false);
        Assert.Equal("no longer listed", Unreachable.Short(gone));
        Assert.Equal("This person is no longer listed.", Unreachable.Sentence(UnreachableReason.NotInDirectory));
    }

    [Fact]
    public void Every_reason_has_words_in_both_forms()
    {
        foreach (var reason in Enum.GetValues<UnreachableReason>().Where(r => r is not UnreachableReason.None))
        {
            Assert.False(string.IsNullOrWhiteSpace(Unreachable.Sentence(reason)));
            Assert.False(string.IsNullOrWhiteSpace(Unreachable.Short(reason)));
        }
    }

    [Theory]
    [InlineData(3, 4, "4 Mar")]
    [InlineData(12, 31, "31 Dec")]
    [InlineData(null, 4, "—")]
    [InlineData(13, 1, "—")]
    public void A_birthday_reads_as_day_and_month(int? month, int? day, string expected) =>
        Assert.Equal(expected, Birthday.Short(month, day));
}
