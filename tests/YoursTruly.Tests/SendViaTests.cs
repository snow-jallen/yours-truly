using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class SendViaTests
{
    /// <summary>Every option on the screen does what it says. "Everyone by phone call"
    /// was once matched against the words "Everyone by voice" and quietly did nothing.</summary>
    [Theory]
    [InlineData("However each person prefers", null)]
    [InlineData("Everyone by email", Channel.Email)]
    [InlineData("Everyone by text", Channel.Text)]
    [InlineData("Everyone by phone call", Channel.Voice)]
    public void Each_option_carries_the_channel_its_label_names(string label, Channel? channel)
    {
        var option = Assert.Single(SendVia.All, o => o.Label == label);
        Assert.Equal(channel, option.Channel);
        Assert.Equal(label, option.ToString());
    }

    [Fact]
    public void Every_channel_that_can_be_sent_on_has_an_option()
    {
        foreach (var channel in Channels.Deliverable)
            Assert.Equal(channel, SendVia.For(channel).Channel);
        Assert.Same(SendVia.EachPersonsChoice, SendVia.For(null));
        Assert.Same(SendVia.EachPersonsChoice, SendVia.For(Channel.WhatsApp));
    }

    [Fact]
    public void Calling_everyone_counts_calls_rather_than_nothing()
    {
        var person = new Recipient(Guid.NewGuid(), "Ashgrove", "Adelaide", "Ashgrove, Adelaide",
            null, null, null, ChannelSet.None, "a@example.com", "+14355550111", true);

        var summary = Audience.Summarise([person], SendVia.Call.Channel);

        Assert.Equal(1, summary.Count(Channel.Voice));
        Assert.Equal(1, summary.WillReceive);
    }
}
