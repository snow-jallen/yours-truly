namespace YoursTruly.Core.Domain;

/// <summary>Phone numbers are stored in the form a service will dial — +14355550100 —
/// and shown in the form people read them in. Nobody in a directory thinks of their
/// neighbour's number as a plus and eleven digits.</summary>
public static class PhoneFormat
{
    /// <summary>"(435) 555-0100". Anything that is not a plain North American number
    /// comes back as it went in, since guessing at an unfamiliar shape reads worse than
    /// leaving it alone.</summary>
    public static string ForDisplay(string? number)
    {
        var raw = (number ?? "").Trim();
        if (raw.Length == 0) return "";

        // Read the way everything else reads it, so a number from another country is
        // never squeezed into North American brackets.
        if (PhoneNumber.Parse(raw) is not { E164: ['+', '1', ..] } parsed) return raw;
        var digits = parsed.E164[2..];

        return $"({digits[..3]}) {digits[3..6]}-{digits[6..]}";
    }
}
