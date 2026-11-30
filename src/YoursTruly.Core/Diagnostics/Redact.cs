using System.Text.RegularExpressions;
using YoursTruly.Core.Domain;

namespace YoursTruly.Core.Diagnostics;

/// <summary>Turns the things worth logging into forms that are still recognisable but
/// are not somebody's contact details.
///
/// A log is written so it can be sent to whoever is helping, which makes it a copy of
/// the directory unless it is deliberately not one. Names never go in at all. An
/// address goes in only far enough to tell one from another.</summary>
public static partial class Redact
{
    /// <summary>"a.ashgrove@example.com" becomes "a…e@e…m". Enough to match against a
    /// person on screen, not enough to write to them.</summary>
    public static string Address(string? value)
    {
        var raw = (value ?? "").Trim();
        if (raw.Length == 0) return "";

        var at = raw.IndexOf('@');
        if (at > 0) return $"{Ends(raw[..at])}@{Ends(raw[(at + 1)..])}";

        var digits = YoursTruly.Core.Domain.PhoneNumber.Digits(raw);
        return digits.Length >= 4
            ? $"…{digits[^2..]} ({digits.Length} digits)"
            : Ends(raw);
    }

    /// <summary>A file path with the user's home folder replaced, since it carries their
    /// name and they did not choose to share it — and the name itself wherever else it
    /// turns up, such as a folder on another drive. Windows paths are compared without
    /// regard to case, because Windows does not regard it either.</summary>
    public static string Path(string? value)
    {
        var raw = (value ?? "").Trim();
        if (raw.Length == 0) return "";

        var caseless = OperatingSystem.IsWindows();
        var comparison = caseless ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (home.Length > 0)
        {
            raw = raw.Replace(home, "~", comparison);
            if (caseless) raw = raw.Replace(home.Replace('\\', '/'), "~", comparison);
        }

        var user = Environment.UserName;
        return user.Length >= 3 ? raw.Replace(user, "(user)", comparison) : raw;
    }

    /// <summary>What somebody wrote is theirs. The log records that there was a message
    /// and how big it was, never a word of it.</summary>
    public static string Text(string? value) =>
        value is null ? "(none)" : $"({value.Length} characters)";

    /// <summary>A provider's failure, or an exception's message, with anything that
    /// identifies somebody masked — those messages routinely repeat the number or the
    /// address that failed, and an exception about a file names its path.
    ///
    /// The whole message is searched rather than its words one at a time: a number is
    /// usually printed with spaces in it ("+44 7700 900123", "(435) 555-0100"), and
    /// split on the spaces no one piece looked like a number. Any run of digits joined
    /// by spaces, dots, dashes, brackets or slashes that adds up to seven or more is
    /// masked, which takes the odd date with it; a log a little less useful is the
    /// right way to be wrong. A message that has been URL-encoded — an address quoted
    /// back from a web request as "a.b%40example.com" — is decoded first, so the address
    /// is seen for what it is.</summary>
    public static string Failure(string? message)
    {
        var text = (message ?? "").Trim();
        if (text.Length == 0) return "";

        if (text.Contains('%', StringComparison.Ordinal)) text = Uri.UnescapeDataString(text);

        text = Path(text);
        text = EmailAddress().Replace(text, m => Address(m.Value));
        text = DigitRun().Replace(text, m =>
            PhoneNumber.Digits(m.Value).Length >= 7 ? Address(m.Value) : m.Value);
        return text;
    }

    [GeneratedRegex(@"[A-Za-z0-9._%+'\-]+@[A-Za-z0-9\-]+(?:\.[A-Za-z0-9\-]+)+")]
    private static partial Regex EmailAddress();

    [GeneratedRegex(@"\+?\d(?:[\s.\-()/]{0,3}\d)+")]
    private static partial Regex DigitRun();

    private static string Ends(string part) =>
        part.Length <= 2 ? new string('…', part.Length) : $"{part[0]}…{part[^1]}";
}
