namespace YoursTruly.Core.Domain;

/// <summary>What one send did, counted from its record: messages and people are
/// different numbers once somebody can ask for a text and an e-mail both.</summary>
/// <param name="MessagesSent">Copies the provider accepted.</param>
/// <param name="PeopleReached">People at least one of whose copies went.</param>
/// <param name="People">Everybody the send was for.</param>
/// <param name="Failed">Copies the provider refused.</param>
/// <param name="LeftOut">People none of whose copies was even tried — no way to reach
/// them, a channel not set up, or a send stopped before it got to them.</param>
/// <param name="MaybeSent">Copies nobody can say went or not: with the provider when
/// the send stopped, or taken by it and never answered for.</param>
public sealed record SendTally(int MessagesSent, int PeopleReached, int People, int Failed, int LeftOut, int MaybeSent)
{
    /// <summary>People this send has not reached, for "315 haven't been sent anything".</summary>
    public int NotReached => Math.Max(0, People - PeopleReached);
}

/// <summary>The line under the Send button once a send has finished, stopped or
/// broken off, and how loudly to say it.</summary>
public static class SendResult
{
    public const string SeeWho = "see who on Sent messages";

    /// <summary>"Sent 140 messages to 120 people. 4 didn't go and 2 were left out — see
    /// who on Sent messages."</summary>
    public static (string Line, Tone Tone) Finished(SendTally t)
    {
        var line = $"Sent {Messages(t.MessagesSent)} to {People(t.PeopleReached)}.";

        var trouble = new List<string>();
        if (t.Failed > 0) trouble.Add($"{t.Failed} didn’t go");
        if (t.MaybeSent > 0) trouble.Add($"{t.MaybeSent} may or may not have gone");
        if (t.LeftOut > 0) trouble.Add($"{t.LeftOut} {(t.LeftOut == 1 ? "was" : "were")} left out");

        if (trouble.Count == 0) return (line, Tone.Good);

        line += $" {Join(trouble)} — {SeeWho}.";
        return (line, t.MessagesSent == 0 ? Tone.Crit : Tone.Warn);
    }

    /// <summary>The user pressed Stop, or closed the window and chose to stop.</summary>
    public static (string Line, Tone Tone) Stopped(SendTally t) =>
        ($"Stopped. {People(t.PeopleReached)} {(t.PeopleReached == 1 ? "has" : "have")} it; "
         + $"{t.NotReached} {(t.NotReached == 1 ? "hasn’t" : "haven’t")} been sent anything. "
         + "Use “Send to the rest” on Sent messages to finish.",
         Tone.Warn);

    /// <summary>Something went wrong part way. Pressing Send again would send it to
    /// everybody again, so this points at the button that does not.</summary>
    public static (string Line, Tone Tone) BrokeOff(SendTally? t) =>
        ((t is null || t.PeopleReached == 0
             ? "The send stopped because something went wrong, before anybody was sent anything. "
             : $"The send stopped part way because something went wrong. {People(t.PeopleReached)} "
               + $"{(t.PeopleReached == 1 ? "has" : "have")} it. ")
         + "Open Sent messages and use “Send to the rest” to finish — pressing Send here again "
         + "would send it to everyone again.",
         Tone.Crit);

    private static string Messages(int n) => n == 1 ? "1 message" : $"{n} messages";
    private static string People(int n) => n == 1 ? "1 person" : $"{n} people";

    private static string Join(List<string> parts)
    {
        var joined = parts.Count == 1
            ? parts[0]
            : $"{string.Join(", ", parts.Take(parts.Count - 1))} and {parts[^1]}";
        return char.ToUpperInvariant(joined[0]) + joined[1..];
    }
}
