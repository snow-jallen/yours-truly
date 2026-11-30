namespace YoursTruly.Core.Domain;

/// <summary>What a column heading says about the order of the list beneath it: an arrow
/// you can see, and a sentence a screen reader can say. Without either, pressing a
/// heading reorders the list with nothing to say which way, or that it did.</summary>
public static class SortHeading
{
    public const string Up = "▲";
    public const string Down = "▼";

    /// <summary>"NAME ▲" for the column the list is in order of; just "NAME" for the others.</summary>
    public static string Label(AudienceSortKey column, string title, AudienceSort current) =>
        current.Key == column ? $"{title} {(current.Descending ? Down : Up)}" : title;

    /// <summary>"Name, sorted A to Z", or "Age, press to sort by it" for a column the
    /// list is not in order of.</summary>
    public static string Spoken(AudienceSortKey column, string title, AudienceSort current)
    {
        if (current.Key != column) return $"{title}, press to sort by it";
        var (up, down) = column switch
        {
            AudienceSortKey.Age => ("youngest first", "oldest first"),
            AudienceSortKey.Birthday => ("January first", "December first"),
            AudienceSortKey.Channel => ("email first", "phone call first"),
            _ => ("A to Z", "Z to A"),
        };
        return $"{title}, sorted {(current.Descending ? down : up)}";
    }
}
