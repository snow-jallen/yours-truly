namespace YoursTruly.Core.Domain;

/// <summary>A way of choosing, for many people at once, how each of them hears from
/// you. Every person starts with nothing chosen — no file says how somebody wants to be
/// contacted, so an import never decides it — which leaves a fresh list with nobody
/// reachable until somebody chooses. This is that choice, made deliberately by the
/// user, for the people they are looking at.
///
/// Never applied by an import: chosen channels are the app's field, not the file's.</summary>
public enum ChannelRule
{
    /// <summary>E-mail where there is an address, otherwise a text where there is a number.</summary>
    EmailElseText = 1,
    EmailOnly = 2,
    TextOnly = 3,
}

public sealed record ChannelRuleChoice(ChannelRule Rule, string Label)
{
    public static readonly IReadOnlyList<ChannelRuleChoice> All =
    [
        new(ChannelRule.EmailElseText, "Email where there’s an address, otherwise text"),
        new(ChannelRule.EmailOnly, "Email only"),
        new(ChannelRule.TextOnly, "Text only"),
    ];

    public override string ToString() => Label;
}

public static class ChannelRules
{
    /// <summary>What the rule chooses for somebody with or without each kind of address,
    /// or null to leave them as they are — choosing e-mail for somebody with no e-mail
    /// address would only swap a choice that might work for one that cannot.</summary>
    public static ChannelSet? Choose(ChannelRule rule, bool hasEmail, bool hasPhone) => rule switch
    {
        ChannelRule.EmailElseText when hasEmail => ChannelSet.Of(Channel.Email),
        ChannelRule.EmailElseText when hasPhone => ChannelSet.Of(Channel.Text),
        ChannelRule.EmailOnly when hasEmail => ChannelSet.Of(Channel.Email),
        ChannelRule.TextOnly when hasPhone => ChannelSet.Of(Channel.Text),
        _ => null,
    };

    /// <summary>"Chose email for 300 people and text for 120. 7 have neither an address
    /// nor a number to use, so they were left as they were."</summary>
    public static string Describe(int email, int text, int leftAlone)
    {
        static string People(int n) => n == 1 ? "1 person" : $"{n} people";

        var chose = (email, text) switch
        {
            (0, 0) => "Nothing was changed.",
            (_, 0) => $"Chose email for {People(email)}.",
            (0, _) => $"Chose text for {People(text)}.",
            _ => $"Chose email for {People(email)} and text for {text}.",
        };

        return leftAlone == 0
            ? chose
            : $"{chose} {People(leftAlone)} {(leftAlone == 1 ? "has" : "have")} nothing to use for that, so "
              + $"{(leftAlone == 1 ? "was" : "were")} left as before.";
    }
}
