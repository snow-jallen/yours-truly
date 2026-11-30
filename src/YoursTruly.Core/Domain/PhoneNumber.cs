using System.Text.RegularExpressions;

namespace YoursTruly.Core.Domain;

/// <summary>A number a service can dial, in E.164 — "+14355550100" — and whether its
/// area code was supplied rather than printed.
///
/// One reading of a printed number, used by the importer, the display, the search box
/// and the log. Four slightly different readings is how a number written with a foreign
/// country code used to become a North American number belonging to somebody else: the
/// plus was thrown away with the punctuation and the digits that were left looked like
/// a North American number.
///
/// The rule is deliberately narrow, because a wrong number is worse than no number —
/// no number is said out loud on the send screen, and a wrong one texts a stranger:
///
/// * Written with a leading <c>+</c> and 8 to 15 digits: kept as written, whatever the
///   country, less a trunk 0 printed in brackets ("+44 (0)20 ..."). A North American one (<c>+1</c>) must still be a real one.
/// * Ten digits that make a North American number, or eleven starting with 1: +1.
/// * Seven digits, only when an area code has been supplied — and then marked as
///   assumed, so the app can say so rather than quietly dial the wrong state.
/// * Anything else is not a number this can read, and is null.
///
/// An extension ("x123", "ext. 4", "extension 12") is not part of what gets dialled
/// and is dropped before any digits are counted.</summary>
public sealed partial record PhoneNumber(string E164, bool AreaCodeAssumed)
{
    public static PhoneNumber? Parse(string? printed, string? areaCode = null)
    {
        var text = WithoutExtension(printed ?? "").Trim();
        if (text.Length == 0) return null;

        // "+44 (0)20 ..." prints the trunk 0 that is dialled only from inside the
        // country; after a country code it is not part of the number.
        if (text.StartsWith('+')) text = TrunkZero().Replace(text, "");

        var digits = Digits(text);

        if (text.StartsWith('+'))
        {
            if (digits.Length is < 8 or > 15) return null;
            if (digits[0] == '1')
                return digits.Length == 11 && IsNorthAmerican(digits[1..])
                    ? new PhoneNumber($"+{digits}", false)
                    : null;
            return new PhoneNumber($"+{digits}", false);
        }

        return digits.Length switch
        {
            10 when IsNorthAmerican(digits) => new PhoneNumber($"+1{digits}", false),
            11 when digits[0] == '1' && IsNorthAmerican(digits[1..]) => new PhoneNumber($"+{digits}", false),
            7 when AreaCode(areaCode) is string area && IsNorthAmerican(area + digits)
                => new PhoneNumber($"+1{area}{digits}", true),
            _ => null,
        };
    }

    /// <summary>The area code as a usable one, or null: three digits, not starting with
    /// 0 or 1. Anything else — blank, "none", "4355" — is treated as no area code at
    /// all, which makes a seven-digit number unreadable rather than wrong.</summary>
    public static string? AreaCode(string? value)
    {
        var text = (value ?? "").Trim();
        return text.Length == 3 && text.All(char.IsAsciiDigit) && text[0] is >= '2' and <= '9'
            ? text
            : null;
    }

    /// <summary>Just the digits, ignoring everything printed around them.</summary>
    public static string Digits(string? value) =>
        new((value ?? "").Where(char.IsAsciiDigit).ToArray());

    /// <summary>What the number is, as near as can be said without an area code: the
    /// E.164 form when there is one and the digits otherwise. For telling whether two
    /// printings are the same number, so a re-export that writes "(435) 555-0100" where
    /// the last one wrote "435-555-0100" is not a change.</summary>
    public static string Key(string? printed) =>
        Parse(printed)?.E164 ?? Digits(WithoutExtension(printed ?? ""));

    /// <summary>A North American number: [2-9]XX [2-9]XX XXXX.</summary>
    private static bool IsNorthAmerican(string tenDigits) =>
        tenDigits.Length == 10
        && tenDigits[0] is >= '2' and <= '9'
        && tenDigits[3] is >= '2' and <= '9';

    private static string WithoutExtension(string text) => Extension().Replace(text, "");

    [GeneratedRegex(@"\s*(?:(?<![a-z])(?:extension|ext|x)(?![a-z])\.?|#)\s*\d+\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Extension();

    [GeneratedRegex(@"\(\s*0\s*\)")]
    private static partial Regex TrunkZero();
}
