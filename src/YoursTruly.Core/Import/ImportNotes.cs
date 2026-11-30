namespace YoursTruly.Core.Import;

/// <summary>What the import screen says about a plan beyond the counts: who was left
/// alone and why, who might be somebody already on the list under another name, and
/// which cells could not be read. Every one of these is a fact about somebody's
/// details that a silent import would have got wrong without anybody knowing.
///
/// Kept here rather than in the screen, where it can be tested, and so the screen only
/// shows the sentences.</summary>
public static class ImportNotes
{
    /// <summary>"2 people share a name with more than one person on your list and were
    /// left alone — check them on People: Ann Smith, Ben Jones." Null when nobody did.</summary>
    public static string? Ambiguous(ImportPlan plan)
    {
        if (plan.Ambiguous.Count == 0) return null;
        var people = plan.Ambiguous.Sum(a => Math.Max(1, a.Incoming.Count));
        var names = string.Join(", ", plan.Ambiguous.Take(6).Select(a => a.Name))
                    + (plan.Ambiguous.Count > 6 ? $" and {plan.Ambiguous.Count - 6} more" : "");
        return $"{People(people)} {(people == 1 ? "shares" : "share")} a name with more than one person on "
               + $"your list and {(people == 1 ? "was" : "were")} left alone — check them on People: {names}.";
    }

    /// <summary>One line each: "Maybe the same person: Jane Smith → Jane Doe (same
    /// e-mail address)". Shown, never acted on.</summary>
    public static IReadOnlyList<string> PossiblyRenamed(ImportPlan plan) =>
        [.. plan.PossiblyRenamed.Select(r =>
            $"Maybe the same person: {Full(r.Existing.FirstName, r.Existing.LastName)} → "
            + $"{Full(r.Incoming.FirstName, r.Incoming.LastName)} (same {r.Shared})")];

    /// <summary>"3 birthdays couldn't be read and were left as they were", one per field,
    /// then several e-mails in one cell and rows that were the same person twice.</summary>
    public static IReadOnlyList<string> Unreadable(ImportPlan plan)
    {
        var lines = new List<string>();
        foreach (var (field, count) in plan.Unreadable.Where(u => u.Value > 0).OrderBy(u => u.Key))
            lines.Add($"{Count(count, Noun(field))} couldn’t be read and {(count == 1 ? "was" : "were")} left as {(count == 1 ? "it was" : "they were")}.");

        if (plan.SeveralEmails > 0)
            lines.Add($"{People(plan.SeveralEmails)} had more than one e-mail address in one cell; the first was used.");
        if (plan.MergedRows > 0)
            lines.Add($"{Count(plan.MergedRows, ("row", "rows"))} listed somebody already in the file again, "
                      + $"and {(plan.MergedRows == 1 ? "was" : "were")} taken as one person in each of their groups.");
        return lines;
    }

    /// <summary>The question asked before marking most of a list as gone: "This file is
    /// missing 380 of the 412 people on ‘Soccer team’. Is it the whole list?"</summary>
    public static string MostOfTheListMissing(ImportPlan plan, string listName) =>
        $"This file is missing {plan.Deactivated.Count} of the {plan.ListedBefore} people on "
        + $"‘{listName}’. Is it the whole list?";

    private static (string One, string Many) Noun(ImportField field) => field switch
    {
        ImportField.Email => ("e-mail address", "e-mail addresses"),
        ImportField.Phone => ("phone number", "phone numbers"),
        ImportField.Age => ("age", "ages"),
        ImportField.Birthday => ("birthday", "birthdays"),
        ImportField.Name or ImportField.FirstName or ImportField.LastName => ("name", "names"),
        _ => ("cell", "cells"),
    };

    private static string Count(int n, (string One, string Many) noun) => $"{n} {(n == 1 ? noun.One : noun.Many)}";

    private static string People(int n) => n == 1 ? "1 person" : $"{n} people";

    private static string Full(string first, string last) =>
        string.IsNullOrWhiteSpace(first) ? last.Trim() : $"{first.Trim()} {last.Trim()}";
}
