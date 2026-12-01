using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class ChannelRuleTests
{
    [Theory]
    [InlineData(ChannelRule.EmailElseText, true, true, Channel.Email)]
    [InlineData(ChannelRule.EmailElseText, false, true, Channel.Text)]
    [InlineData(ChannelRule.EmailElseText, true, false, Channel.Email)]
    [InlineData(ChannelRule.EmailElseText, false, false, null)]
    [InlineData(ChannelRule.EmailOnly, true, true, Channel.Email)]
    [InlineData(ChannelRule.EmailOnly, false, true, null)]
    [InlineData(ChannelRule.TextOnly, true, true, Channel.Text)]
    [InlineData(ChannelRule.TextOnly, true, false, null)]
    public void Each_rule_chooses_what_it_says_and_leaves_alone_what_it_cannot_use(
        ChannelRule rule, bool hasEmail, bool hasPhone, Channel? expected)
    {
        var chosen = ChannelRules.Choose(rule, hasEmail, hasPhone);
        if (expected is null) Assert.Null(chosen);
        else Assert.Equal(ChannelSet.Of(expected.Value), chosen);
    }

    [Fact]
    public void Every_rule_is_offered_with_a_label()
    {
        Assert.Equal(Enum.GetValues<ChannelRule>(), ChannelRuleChoice.All.Select(c => c.Rule));
        Assert.All(ChannelRuleChoice.All, c => Assert.False(string.IsNullOrWhiteSpace(c.Label)));
    }

    [Fact]
    public void Says_what_it_chose()
    {
        Assert.Equal("Chose email for 300 people and text for 120. 7 people have nothing to use for that, so were left as before.",
            ChannelRules.Describe(300, 120, 7));
        Assert.Equal("Chose text for 1 person.", ChannelRules.Describe(0, 1, 0));
        Assert.Equal("Nothing was changed. 1 person has nothing to use for that, so was left as before.",
            ChannelRules.Describe(0, 0, 1));
    }
}
