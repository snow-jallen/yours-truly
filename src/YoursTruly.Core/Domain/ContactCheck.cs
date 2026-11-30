using System.Text.RegularExpressions;

namespace YoursTruly.Core.Domain;

/// <summary>Whether something typed into the person editor could be an address or a
/// number at all, and when it could not, what to say. Not a promise that it works —
/// only that it is not obviously mistyped, which is the mistake worth catching before
/// a message goes nowhere.</summary>
public static partial class ContactCheck
{
    /// <summary>Null when blank or plausible; otherwise a sentence for the screen.</summary>
    public static string? Email(string? typed)
    {
        var value = (typed ?? "").Trim();
        if (value.Length == 0 || Plausible().IsMatch(value)) return null;
        return "That doesn’t look like an e-mail address — check for a missing @ or dot.";
    }

    /// <summary>Null when blank or readable as a number to text or call; otherwise a
    /// sentence saying what is wrong, including the case of seven digits with no area
    /// code anywhere to take one from.</summary>
    public static string? Phone(string? typed, string? areaCode)
    {
        var value = (typed ?? "").Trim();
        if (value.Length == 0 || PhoneNumber.Parse(value, areaCode) is not null) return null;

        var digits = value.Count(char.IsAsciiDigit);
        return digits == 7 && areaCode is null
            ? "That number has no area code. Type it in full, or put your area code into Setup so Yours Truly can add it."
            : "That doesn’t look like a phone number — type it with its area code, such as (435) 555-0100.";
    }

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s.]{2,}$")]
    private static partial Regex Plausible();
}
