using System.Text.RegularExpressions;

namespace YoursTruly.Core.Import;

/// <summary>What an e-mail address and a phone number look like, in one place.
///
/// Every reader asks the same two questions of a run of text — is there an address in
/// it, is there a number — and they used to ask them with three slightly different
/// copies of the same patterns, which meant a number one reader found another missed.
///
/// The text comes from a file somebody else made, so none of it is trusted. Every
/// pattern here either runs on <see cref="RegexOptions.NonBacktracking"/>, which is
/// linear in the length of the input whatever the input is, or — where it needs a
/// lookaround, which that engine cannot do — carries a match timeout; and no line is
/// matched past <see cref="LongestLine"/> characters.</summary>
public static class ContactPatterns
{
    /// <summary>No line of a list of people is anywhere near this long. A line that is
    /// is not a person, and matching all of it costs time and buys nothing.</summary>
    public const int LongestLine = 1000;

    /// <summary>The fewest and most digits a phone number written with a country code
    /// carries. The ITU puts the ceiling at fifteen; anything under eight is a
    /// fragment.</summary>
    private const int FewestDigits = 8, MostDigits = 15;

    /// <summary>How long a pattern that cannot run on the linear engine is given
    /// before it is taken to have found nothing.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromMilliseconds(250);

    private const RegexOptions Linear = RegexOptions.NonBacktracking | RegexOptions.CultureInvariant;

    /// <summary>An address somewhere in a run of text.</summary>
    private static readonly Regex EmailIn =
        new(@"[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}", Linear);

    /// <summary>A value that is an address and nothing else: one @, no spaces, and a
    /// dot after the @. Two addresses run together have two @s and are not one.</summary>
    private static readonly Regex EmailWhole = new(@"^[^\s@]+@[^\s@]+\.[^\s@]+$", Linear);

    /// <summary>A North American number, in any of the ways it is printed. The
    /// lookarounds keep it from matching the middle of a longer run of digits, so they
    /// stay, and the pattern runs on a timeout instead.</summary>
    private static readonly Regex NorthAmerican = new(
        @"(?<![\d-])(\+?1[ .\-]?)?\(?\d{3}\)?[ .\-]\d{3}[ .\-]\d{4}(?![\d-])",
        RegexOptions.CultureInvariant, Patience);

    /// <summary>A number written with its country code: a plus, then digits with the
    /// usual separators. How many digits is checked afterwards, which is easier to read
    /// than a pattern that counts them.</summary>
    private static readonly Regex International = new(@"\+\d[\d .\-()]{5,24}\d", Linear);

    /// <summary>The halves of a wrapped cell, joined with nothing, that make a phone
    /// number — see <see cref="ColumnLayout"/>.</summary>
    private static readonly Regex PhoneWhole = new(@"^[-+()\d. ]{7,20}$", Linear);

    /// <summary>The text, cut down to the longest line worth matching.</summary>
    public static string Clip(string? text)
    {
        text ??= "";
        return text.Length <= LongestLine ? text : text[..LongestLine];
    }

    /// <summary>The first e-mail address in this text, or null.</summary>
    public static string? FindEmail(string? text)
    {
        var match = EmailIn.Match(Clip(text));
        return match.Success ? match.Value : null;
    }

    public static bool HasEmail(string? text) => FindEmail(text) is not null;

    /// <summary>True when the whole value is a single e-mail address.</summary>
    public static bool IsEmail(string? text) => EmailWhole.IsMatch(Clip(text));

    /// <summary>The first phone number in this text, or null: a North American one if
    /// there is one, otherwise one written with a country code.</summary>
    public static string? FindPhone(string? text)
    {
        var clipped = Clip(text);
        try
        {
            var match = NorthAmerican.Match(clipped);
            if (match.Success) return match.Value.Trim();
        }
        catch (RegexMatchTimeoutException)
        {
            // Treated as nothing found. A line that takes this long is not a person.
        }

        foreach (Match match in International.Matches(clipped))
        {
            // The pattern is greedy, so a number followed by a year or a second number
            // comes back with too many digits; the trailing groups are dropped until it
            // is the size of a phone number or there is nothing left to drop.
            var candidate = match.Value.Trim();
            while (candidate.Count(char.IsDigit) > MostDigits && candidate.LastIndexOf(' ') is var cut and > 0)
                candidate = candidate[..cut].TrimEnd(' ', '.', '-', '(');
            var digits = candidate.Count(char.IsDigit);
            if (digits is >= FewestDigits and <= MostDigits) return candidate;
        }
        return null;
    }

    public static bool HasPhone(string? text) => FindPhone(text) is not null;

    /// <summary>True when the whole value is made of what a phone number is made of.</summary>
    public static bool IsPhoneShaped(string? text) => PhoneWhole.IsMatch(Clip(text));
}
