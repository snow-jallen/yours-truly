namespace YoursTruly.Core.Domain;

/// <summary>Why somebody cannot be reached, in words — one place, so the line beside
/// their name on Send and the reason written into the record of a send say the same
/// thing.</summary>
public static class Unreachable
{
    /// <summary>A whole sentence, for the record of a send.</summary>
    public static string Sentence(UnreachableReason reason) => reason switch
    {
        UnreachableReason.NoChannelChosen => "Nobody has chosen how to contact this person yet.",
        UnreachableReason.MissingAddress => "There is no address or number for the way they hear from you.",
        UnreachableReason.ChannelNotSupported => "Yours Truly cannot send the way they prefer yet.",
        UnreachableReason.NotInDirectory => "This person is no longer listed.",
        _ => "This person could not be reached.",
    };

    /// <summary>A few words, for the space beside a name: "no email address", "no
    /// phone number", or both when every channel chosen is missing its address.</summary>
    public static string Short(Recipient person)
    {
        var why = person.Reachability;
        if (why.Reason is not UnreachableReason.MissingAddress) return Short(why.Reason);

        var missing = person.Reachabilities
            .Where(r => r.Reason is UnreachableReason.MissingAddress)
            .Select(r => r.Channel is Channel.Email ? "email address" : "phone number")
            .Distinct()
            .ToList();
        return "no " + string.Join(" or ", missing);
    }

    public static string Short(UnreachableReason reason) => reason switch
    {
        UnreachableReason.NoChannelChosen => "no channel chosen",
        UnreachableReason.MissingAddress => "no address for that",
        UnreachableReason.ChannelNotSupported => "channel not supported yet",
        UnreachableReason.NotInDirectory => "no longer listed",
        _ => "cannot be reached",
    };
}

/// <summary>A birthday as the lists print it: "4 Mar". No year is ever known.</summary>
public static class Birthday
{
    public static readonly IReadOnlyList<string> MonthNames =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    public static string Short(int? month, int? day) =>
        month is >= 1 and <= 12 && day is int d ? $"{d} {MonthNames[month.Value - 1]}" : "—";
}
