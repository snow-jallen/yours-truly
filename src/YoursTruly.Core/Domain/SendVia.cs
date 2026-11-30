namespace YoursTruly.Core.Domain;

/// <summary>One of the choices in "Send …": everybody the way they chose, or everybody
/// one way for this one send — something urgent enough to text the people who are
/// normally e-mailed.
///
/// A record carrying the channel rather than a string matched against the label. The
/// string version offered "Everyone by phone call" and listened for "Everyone by
/// voice", so choosing it silently did nothing.</summary>
public sealed record SendVia(string Label, Channel? Channel)
{
    public static readonly SendVia EachPersonsChoice = new("However each person prefers", null);
    public static readonly SendVia Email = new("Everyone by email", Domain.Channel.Email);
    public static readonly SendVia Text = new("Everyone by text", Domain.Channel.Text);
    public static readonly SendVia Call = new("Everyone by phone call", Domain.Channel.Voice);

    public static readonly IReadOnlyList<SendVia> All = [EachPersonsChoice, Email, Text, Call];

    /// <summary>The choice for a channel, or each person's own when there is none —
    /// what a saved draft is read back into.</summary>
    public static SendVia For(Channel? channel) =>
        All.FirstOrDefault(o => o.Channel == channel) ?? EachPersonsChoice;

    /// <summary>What a drop-down shows.</summary>
    public override string ToString() => Label;
}
