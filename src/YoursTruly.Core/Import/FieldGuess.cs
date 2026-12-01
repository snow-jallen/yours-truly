namespace YoursTruly.Core.Import;

/// <summary>What a column heading is probably for.
///
/// This is a guess and is treated as one: everything it decides is shown on the import
/// screen and can be changed before anything is written. That is what lets the reader
/// be generous — a heading it has never seen is offered as a group rather than
/// refused, and the user moves it if that is wrong.</summary>
public static class FieldGuess
{
    /// <summary>Phrases that name a field, tried in this order. The specific come
    /// first: "first name" has to beat "name", and "email address" has to beat
    /// "address", or half the columns of an ordinary file land somewhere silly.
    ///
    /// Each phrase is matched as whole words rather than as a substring, because the
    /// short ones are inside longer words that mean nothing like them — "age" is in
    /// "manager" and "village", and a Manager column is not an age.</summary>
    private static readonly (string[] Words, ImportField Field)[] Known =
    [
        (["e", "mail"], ImportField.Email),
        (["email"], ImportField.Email),

        (["first", "name"], ImportField.FirstName),
        (["given", "name"], ImportField.FirstName),
        (["forename"], ImportField.FirstName),

        (["last", "name"], ImportField.LastName),
        (["surname"], ImportField.LastName),
        (["family", "name"], ImportField.LastName),

        (["mobile"], ImportField.Phone),
        (["phone"], ImportField.Phone),
        (["telephone"], ImportField.Phone),
        (["cell"], ImportField.Phone),

        (["birth", "date"], ImportField.Birthday),
        (["birthdate"], ImportField.Birthday),
        (["birthday"], ImportField.Birthday),
        (["date", "of", "birth"], ImportField.Birthday),
        (["dob"], ImportField.Birthday),

        (["name"], ImportField.Name),
        (["member"], ImportField.Name),
        (["person"], ImportField.Name),
        (["contact"], ImportField.Name),

        (["age"], ImportField.Age),

        // Addresses are read like every other column and then thrown away. the app
        // posts nothing, so carrying where people live earns it nothing and costs a
        // directory's worth of home addresses sitting in a file on a desk.
        (["address"], ImportField.Ignore),
        (["street"], ImportField.Ignore),
        (["city"], ImportField.Ignore),
        (["postcode"], ImportField.Ignore),
        (["zip"], ImportField.Ignore),
        (["gender"], ImportField.Ignore),
        (["sex"], ImportField.Ignore),
    ];

    /// <summary>Words that make a heading about something other than the person on the
    /// row: a team, a class, a school. "Team Name" is the team's name, not the
    /// player's, and an "Age Group" or a "Cell Group" is a group. These headings are
    /// offered as groups, which is what they are.</summary>
    private static readonly HashSet<string> GroupWords =
    [
        "team", "group", "class", "school", "coach", "company", "division", "category", "bracket",
    ];

    /// <summary>Words that make a heading about somebody else: a parent's name is not
    /// the child's. Their e-mail and phone are still kept as a guess — on a children's
    /// roster the parent is exactly who a message goes to — but they lose to the
    /// person's own when both are printed.</summary>
    private static readonly HashSet<string> SomebodyElse =
    [
        "parent", "parents", "guardian", "guardians", "mother", "father", "mom", "mum", "dad",
    ];

    /// <summary>Words that make a heading a fact about the person rather than their
    /// name: "Member Since", "Member ID", "Contact Preference".</summary>
    private static readonly HashSet<string> NotTheName =
    [
        "since", "id", "number", "no", "preference", "preferences", "date", "joined",
    ];

    /// <summary>Words that are a name heading on their own but say little: a "Member"
    /// column is the member, a "Member Status" column is not.</summary>
    private static readonly HashSet<string> WeakNames = ["member", "person", "contact"];

    /// <summary>Words that, beside a weak one, keep it a name: "Member Name", "Full Contact".</summary>
    private static readonly HashSet<string> NameWords =
        ["name", "names", "full", "preferred", "individual", "display"];

    /// <summary>Somebody to ring in an emergency is, by definition, not the person on
    /// the row, and nothing about them is worth importing as theirs.</summary>
    private const string Emergency = "emergency";

    /// <summary>Words that mark a second-best way of reaching somebody.</summary>
    private static readonly HashSet<string> Secondary =
    [
        "work", "office", "business", "fax", "home", "landline", "secondary", "alternate",
        "alternative", "other", "second", "2",
    ];

    /// <summary>The field this heading names, or null when nothing recognises it.
    /// A null is not a failure — the import screen offers it as a group.</summary>
    public static ImportField? For(string? heading)
    {
        var words = Words(heading);
        if (words.Count == 0) return null;

        ImportField? found = null;
        string[]? matched = null;
        foreach (var (phrase, field) in Known)
            if (Contains(words, phrase))
            {
                (found, matched) = (field, phrase);
                break;
            }
        if (found is not { } guess) return null;

        if (words.Contains(Emergency)) return ImportField.Ignore;

        var aGroup = words.Any(GroupWords.Contains);
        switch (guess)
        {
            case ImportField.Name or ImportField.FirstName or ImportField.LastName:
                if (aGroup) return null;
                if (words.Any(SomebodyElse.Contains) || words.Any(NotTheName.Contains)) return ImportField.Ignore;

                // "Member", "Person" and "Contact" name a person only on their own or
                // beside a word that says "name": a "Member Status" column is a status.
                if (matched is [var only] && WeakNames.Contains(only)
                    && words.Any(w => !WeakNames.Contains(w) && !NameWords.Contains(w)))
                    return null;
                break;

            // "Age Group" is a group; "Cell Group" is a group and nobody's number.
            case ImportField.Age or ImportField.Phone when aGroup:
                return null;
        }
        return guess;
    }

    /// <summary>A first reading of every heading in a file at once.
    ///
    /// <see cref="Default"/> asks one heading at a time, so a file printing both a
    /// "Home Phone" and a "Mobile" comes up with two phone columns, which the import
    /// screen then refuses until somebody untangles them. Here, where two headings
    /// claim a field only one column may have, the likeliest keeps it and the others
    /// start as "Don't import" — a mobile over a landline, a person's own address over
    /// a parent's, a plain "Email" over a qualified one. Still only a guess, shown and
    /// changeable before anything is written.</summary>
    public static IReadOnlyList<ImportField> Guess(IReadOnlyList<string> headings)
    {
        var fields = headings.Select(Default).ToArray();

        foreach (var field in fields.Where(f => f.OnlyOnce()).Distinct().ToList())
        {
            var claimants = Enumerable.Range(0, fields.Length).Where(i => fields[i] == field).ToList();
            if (claimants.Count < 2) continue;

            var keep = claimants.OrderBy(i => Rank(headings[i], field)).ThenBy(i => i).First();
            foreach (var i in claimants.Where(i => i != keep)) fields[i] = ImportField.Ignore;
        }
        return fields;
    }

    /// <summary>How unlikely a heading is to be the one column for its field: lower is
    /// likelier. Of two otherwise equal claimants the plainer heading wins — "Email"
    /// over "Newsletter Email".</summary>
    private static int Rank(string heading, ImportField field)
    {
        var words = Words(heading);
        var rank = 0;
        if (words.Any(SomebodyElse.Contains)) rank += 4;
        if (words.Any(Secondary.Contains)) rank += 2;
        if (field is ImportField.Phone && words.Any(w => w is "mobile" or "cell" or "cellphone")) rank -= 1;
        return rank * 10 + words.Count;
    }

    /// <summary>What to start the import screen with: the guess, or a group column for
    /// anything unrecognised, since a column a file bothered to print is usually worth
    /// being able to gather people by.</summary>
    public static ImportField Default(string? heading) => For(heading) ?? ImportField.Groups;

    /// <summary>True for a heading naming one of the fields a list of people is built
    /// around. Finding two of these on one line is what says "this is the heading row".</summary>
    public static bool NamesAPerson(string? heading) =>
        For(heading) is ImportField.Name or ImportField.FirstName or ImportField.LastName
                      or ImportField.Email or ImportField.Phone;

    /// <summary>Lower-cased words, with punctuation treated as a space: "Individual
    /// E-mail" and "individual email" are the same heading, and "(1 Jan)" is two
    /// words rather than one unreadable one.</summary>
    private static IReadOnlyList<string> Words(string? heading) =>
        new string((heading ?? "").Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static bool Contains(IReadOnlyList<string> words, string[] phrase)
    {
        for (var start = 0; start + phrase.Length <= words.Count; start++)
        {
            var matches = true;
            for (var i = 0; i < phrase.Length && matches; i++)
                matches = string.Equals(words[start + i], phrase[i], StringComparison.Ordinal);
            if (matches) return true;
        }
        return false;
    }
}
