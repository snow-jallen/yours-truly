namespace YoursTruly.Core.Domain;

/// <summary>Sending a message again, to the people an earlier send did not reach or
/// did not include. The people who already have it are left unticked rather than
/// hidden, and the Send screen says so — otherwise a list with forty people mysteriously
/// unticked looks like a fault.</summary>
public static class FollowUp
{
    /// <summary>"Left out 42 people who already got this on 3 Oct." Earlier today is
    /// said as such; a different year carries the year, so last October is not read as
    /// this one.</summary>
    public static string Describe(int leftOut, DateTime sentOn, DateTime today)
    {
        var when = When(sentOn, today);

        return leftOut switch
        {
            0 => $"Nobody who is still on your list got this {when}, so nobody has been left out.",
            1 => $"Left out 1 person who already got this {when}.",
            _ => $"Left out {leftOut} people who already got this {when}.",
        };
    }

    /// <summary>"Ticked the 5 people this didn't reach on 3 Oct." For trying an earlier
    /// send again: only the people it was for and did not reach are ticked, so a retry
    /// of a thirty-person group stays thirty people rather than becoming the whole list.</summary>
    public static string Retry(int ticked, DateTime sentOn, DateTime today)
    {
        var when = When(sentOn, today);
        return ticked switch
        {
            0 => $"Everybody this was for {when} has it, or may have it, so nobody is ticked.",
            1 => $"Ticked the 1 person this didn’t reach {when}. Everyone else is unticked.",
            _ => $"Ticked the {ticked} people this didn’t reach {when}. Everyone else is unticked.",
        };
    }

    /// <summary>People whose copy may or may not have gone: it was with the provider
    /// when the send stopped, or the provider took it and then never said. Left
    /// unticked, because sending again may tell them twice, and said out loud, because
    /// leaving them out silently may tell them never.</summary>
    public static string MaybeHaveIt(int maybe) => maybe switch
    {
        0 => "",
        1 => "1 person may already have it (nobody could tell whether their copy went — see Sent messages) — tick them to send again.",
        _ => $"{maybe} may already have it (nobody could tell whether their copy went — see Sent messages) — tick them to send again.",
    };

    private static string When(DateTime sentOn, DateTime today) =>
        sentOn.Date == today.Date ? "earlier today"
        : sentOn.Year == today.Year ? $"on {sentOn:d MMM}"
        : $"on {sentOn:d MMM yyyy}";

    /// <summary>What the sender typed, from the message as it went out: the signature
    /// <see cref="Signature.Compose"/> added is taken off again, so it is not written
    /// into the box and then signed a second time. A message signed with a signature
    /// that has since changed is left exactly as it was; guessing which lines were the
    /// old signature risks cutting off part of the message.</summary>
    public static string Unsign(string sent, string? signature)
    {
        var text = sent.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (Signature.Clean(signature) is not { } sign) return text;

        var signed = $"\n— {sign}";
        if (text == $"— {sign}") return "";
        return text.EndsWith(signed, StringComparison.Ordinal) ? text[..^signed.Length] : text;
    }
}
