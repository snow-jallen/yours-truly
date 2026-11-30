namespace YoursTruly.Core.Import;

/// <summary>Telling a person's name from everything else printed near it.
///
/// Names have no syntax. An e-mail address announces itself and a phone number very
/// nearly does; a name is just words, and the only thing separating "Padme Amidala"
/// from "Galactic Senate" is that one of them is a person. So this is mostly about what
/// a name is definitely not.</summary>
public static class PersonName
{
    /// <summary>At most this many words, not counting the small words inside a
    /// surname. Past four it is a sentence, not a name.</summary>
    private const int MostWords = 4;

    /// <summary>The lower-case words that sit inside a name — "Ludwig van Beethoven",
    /// "Maria de la Cruz" — and only inside one: a run never starts with one, and one
    /// left dangling at the end of a run is not taken.</summary>
    private static readonly HashSet<string> Particles = new(StringComparer.Ordinal)
    {
        "van", "von", "der", "den", "de", "del", "della", "la", "le", "da", "di", "das", "dos",
        "du", "ter", "ten", "bin", "bint", "ibn", "al", "el", "y",
    };

    /// <summary>The name a run <em>begins</em> with, or null when it does not begin with
    /// one.
    ///
    /// Deliberately not "is this run a name". A run very often carries the name and then
    /// something else — "Padme Amidala SW-011" in a directory, "Luke Skywalker Tatooine
    /// Human" in a table row — and asking whether the whole run is a name throws those
    /// away entirely. Taking the leading run of name-shaped words gets the name out of
    /// all of them and still refuses "COMLINK MESSAGE ADDRESS" and "SPECIES=HUMAN",
    /// whose words carry no lower case at all.</summary>
    public static string? LeadingName(string? text)
    {
        var taken = new List<string>();
        var particles = new List<string>();
        var counted = 0;

        foreach (var word in ContactPatterns.Clip(text).Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var comma = word.EndsWith(',');
            var bare = comma ? word[..^1] : word;

            // Held until a name word follows it, so "Ludwig van Beethoven" is one name
            // and "Ludwig van" is just Ludwig.
            if (taken.Count > 0 && !comma && Particles.Contains(bare))
            {
                particles.Add(bare);
                continue;
            }
            if (!CouldBelongToAName(bare)) break;

            taken.AddRange(particles);
            particles.Clear();

            // A comma after the first word is how a surname-first file writes a name —
            // "Ashgrove, Adelaide" — and it is kept, because it is the thing that later
            // tells the importer which half is the surname. A comma anywhere after that
            // is punctuation ending the name, as in "Verity Winslade, v.winslade@…":
            // the word belongs to the name and the comma does not.
            taken.Add(taken.Count == 0 && comma ? word : bare);
            counted++;
            if (comma && taken.Count > 1) break;
            if (counted == MostWords) break;
        }

        // Initials alone are not somebody's name: "J." is a list marker as often as not.
        if (taken.Count == 0 || taken.All(w => IsInitial(w.TrimEnd(',')))) return null;
        return string.Join(' ', taken);
    }

    /// <summary>A word that could be part of a name.
    ///
    /// In a script with capitals — Latin, Greek, Cyrillic — that means a capital, at
    /// least one lower-case letter after it, and nothing but letters and the punctuation
    /// names actually use. The lower-case letter is what does most of the work: it
    /// rejects an id, a heading and a KEY=VALUE without knowing anything about any of
    /// them. An initial — "J." — is a capital and a full stop. A prefix joined by a
    /// hyphen, as in "al-Rashid", is judged on what follows it.
    ///
    /// In a script without capitals there is nothing to tell a name from a heading by
    /// case, so a word made of letters is accepted; the readers' other checks — a record
    /// that repeats, a contact detail beside it — carry the weight there.</summary>
    internal static bool CouldBelongToAName(string word)
    {
        if (word.Length == 0 || word.Any(char.IsDigit)) return false;
        if (!word.All(c => char.IsLetter(c) || char.GetUnicodeCategory(c) is
                System.Globalization.UnicodeCategory.NonSpacingMark
                or System.Globalization.UnicodeCategory.SpacingCombiningMark
            || c is '-' or '\'' or '’' or '.'))
            return false;

        if (IsInitial(word)) return true;

        var dash = word.IndexOf('-');
        if (dash > 0 && dash < word.Length - 1 && Particles.Contains(word[..dash]))
            return CouldBelongToAName(word[(dash + 1)..]);

        var cased = word.Any(c => char.IsUpper(c) || char.IsLower(c));
        if (!cased) return word.Any(char.IsLetter);

        return word.Length >= 2 && char.IsUpper(word[0]) && word.Any(char.IsLower);
    }

    /// <summary>"J." — or "J.R.", a pair of them run together.</summary>
    private static bool IsInitial(string word)
    {
        if (word.Length < 2 || word.Length % 2 != 0) return false;
        for (var i = 0; i < word.Length; i += 2)
            if (!char.IsUpper(word[i]) || word[i + 1] != '.') return false;
        return true;
    }
}
