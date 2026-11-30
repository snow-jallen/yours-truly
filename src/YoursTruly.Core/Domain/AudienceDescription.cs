namespace YoursTruly.Core.Domain;

/// <summary>Who a send was for, in a few words, as the record of it says: "Activities
/// committee, birthdays in Mar (12)". Written from the filters that chose them, so the
/// history can answer "who was that to?" without listing everybody.</summary>
public static class AudienceDescription
{
    public static string Describe(
        int count,
        IReadOnlyList<string>? groups = null,
        string? channel = null,
        string? birthdayMonth = null,
        string? minAge = null,
        string? maxAge = null,
        string? search = null)
    {
        var parts = new List<string>();
        if (GroupName.Describe([.. groups ?? []]) is { Length: > 0 } named) parts.Add(named);
        if (channel is { Length: > 0 }) parts.Add(channel);
        if (birthdayMonth is { Length: > 0 }) parts.Add($"birthdays in {birthdayMonth}");
        var min = minAge?.Trim() ?? "";
        var max = maxAge?.Trim() ?? "";
        if (min.Length > 0 || max.Length > 0)
            parts.Add($"ages {(min.Length > 0 ? min : "any")}–{(max.Length > 0 ? max : "any")}");
        if (search?.Trim() is { Length: > 0 } term) parts.Add($"matching “{term}”");

        return parts.Count == 0 ? $"Everyone active ({count})" : $"{string.Join(", ", parts)} ({count})";
    }
}
