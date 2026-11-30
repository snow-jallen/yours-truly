using System.Globalization;
using YoursTruly.Core.Domain;

namespace YoursTruly.Core.Import;

/// <summary>Works out what a file would change, without changing anything.
///
/// A file of people carries no stable identifier, so people are matched on their name,
/// folded so that "O’Brien" is "O'Brien" and "Zoë" is "Zoe" (<see cref="TextFold"/>).
/// One person of a name in the file and one on record are the same person. Where a
/// name belongs to more than one person on either side, they are paired by what they
/// share — a birthday, an e-mail address, a phone number — and never by which of them
/// happens to come first in the file: that is how two John Smiths used to swap
/// addresses when an export came out in a different order. What still cannot be told
/// apart is left alone and listed in <see cref="ImportPlan.Ambiguous"/>, for the user
/// to sort out, rather than guessed.</summary>
public static class ImportPlanner
{
    /// <summary>Below this share of the list turning up in the file, deactivating the
    /// rest needs the user to say so: it is far likelier to be the wrong file, or the
    /// wrong list, than most of a team leaving at once.</summary>
    public const double MostOfTheList = 0.2;

    public static ImportPlan Plan(
        IReadOnlyList<NormalizedPerson> incoming,
        IReadOnlyList<ExistingPerson> existing,
        ImportMapping mapping,
        bool deactivateMissing = true)
    {
        var (people, merged) = Merge(incoming);

        var added = new List<NormalizedPerson>();
        var updated = new List<PersonUpdate>();
        var reactivated = new List<PersonReturn>();
        var unchanged = new List<PersonMatch>();
        var ambiguous = new List<AmbiguousMatch>();
        var matched = new HashSet<Guid>();
        var heldBack = new HashSet<Guid>();

        var onRecord = existing.ToLookup(MatchKey);

        foreach (var named in people.GroupBy(MatchKey))
        {
            var pairing = Pair([.. named], [.. onRecord[named.Key]]);

            foreach (var (match, person) in pairing.Pairs)
            {
                matched.Add(match.Id);
                var changes = Diff(match, person, mapping);
                if (!match.IsActive) reactivated.Add(new PersonReturn(match, person));
                else if (changes.Count > 0) updated.Add(new PersonUpdate(match, person, changes));
                else unchanged.Add(new PersonMatch(match, person));
            }

            if (pairing.Ambiguous)
            {
                ambiguous.Add(new AmbiguousMatch(
                    pairing.LeftIncoming[0].DisplayName, pairing.LeftIncoming, pairing.LeftExisting));
                foreach (var e in pairing.LeftExisting) heldBack.Add(e.Id);
            }
            else
            {
                added.AddRange(pairing.LeftIncoming);
            }
        }

        var missing = existing.Where(e => !matched.Contains(e.Id) && !heldBack.Contains(e.Id)).ToList();

        // Somebody added by hand is not in the file and never will be, so their absence
        // from it is not evidence of anything.
        var deactivated = deactivateMissing
            ? missing.Where(e => e.IsActive && !e.AddedByHand).ToList()
            : [];

        var groups = people
            .SelectMany(p => p.Groups)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var listed = existing.Count(e => e.IsActive && !e.AddedByHand);
        var stillListed = existing.Count(e => e.IsActive && !e.AddedByHand && matched.Contains(e.Id));

        return new ImportPlan(added, updated, deactivated, reactivated, unchanged, groups)
        {
            Ambiguous = ambiguous,
            PossiblyRenamed = Renames(added, missing),
            MergedRows = merged,
            Unreadable = people
                .SelectMany(p => p.Unreadable.Where(mapping.Carries))
                .GroupBy(f => f)
                .ToDictionary(g => g.Key, g => g.Count()),
            SeveralEmails = mapping.Carries(ImportField.Email) ? people.Count(p => p.OtherEmails > 0) : 0,
            ListedBefore = listed,
            WouldDeactivateMostOfTheList = deactivated.Count > 0
                && (people.Count == 0 || stillListed < listed * MostOfTheList),
        };
    }

    /// <summary>The name a person is matched on: surname and given name, folded.</summary>
    public static string MatchKey(string lastName, string firstName) =>
        $"{TextFold.Fold(lastName)}\u001f{TextFold.Fold(firstName)}";

    private static string MatchKey(NormalizedPerson p) => MatchKey(p.LastName, p.FirstName);

    private static string MatchKey(ExistingPerson e) => MatchKey(e.LastName, e.FirstName);

    /// <summary>The same person listed twice in one file — in two teams, say — is one
    /// person in two groups, not two people. Rows are only merged when they agree on
    /// everything that identifies somebody; two of a name with different addresses are
    /// two people, and stay two.</summary>
    private static (IReadOnlyList<NormalizedPerson> People, int Merged) Merge(
        IReadOnlyList<NormalizedPerson> incoming)
    {
        var people = new List<NormalizedPerson>();
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var merged = 0;

        foreach (var person in incoming)
        {
            var identity = string.Join('\u001f', MatchKey(person),
                person.Email?.ToLowerInvariant(), PhoneKey(person.PhoneRaw),
                person.BirthMonth, person.BirthDay);

            if (!seen.TryGetValue(identity, out var at))
            {
                seen[identity] = people.Count;
                people.Add(person);
                continue;
            }

            merged++;
            people[at] = people[at] with
            {
                Groups = [.. people[at].Groups.Concat(person.Groups).Distinct(StringComparer.OrdinalIgnoreCase)],
            };
        }

        return (people, merged);
    }

    private sealed record Pairing(
        IReadOnlyList<(ExistingPerson Existing, NormalizedPerson Incoming)> Pairs,
        IReadOnlyList<NormalizedPerson> LeftIncoming,
        IReadOnlyList<ExistingPerson> LeftExisting,
        bool Ambiguous);

    /// <summary>Pairs the people of one name in the file with the people of that name
    /// on record.
    ///
    /// One and one are the same person, whatever else changed — that is how a corrected
    /// birthday or a new address is an update rather than somebody new. With more on
    /// either side, a pair is made only where each is the other's one and only match on
    /// a shared birthday, address or number, which does not depend on the order of the
    /// file. A single one left on each side after that is paired too. Anything else
    /// left on both sides cannot be told apart and is not guessed at.</summary>
    private static Pairing Pair(List<NormalizedPerson> incoming, List<ExistingPerson> existing)
    {
        var pairs = new List<(ExistingPerson, NormalizedPerson)>();

        if (incoming.Count > 1 || existing.Count > 1)
        {
            bool progress;
            do
            {
                progress = false;
                foreach (var person in incoming.ToList())
                {
                    var candidates = existing.Where(e => Shares(e, person)).ToList();
                    if (candidates.Count != 1) continue;
                    var match = candidates[0];
                    if (incoming.Count(p => Shares(match, p)) != 1) continue;

                    pairs.Add((match, person));
                    incoming.Remove(person);
                    existing.Remove(match);
                    progress = true;
                }
            }
            while (progress);
        }

        if (incoming.Count == 1 && existing.Count == 1)
        {
            pairs.Add((existing[0], incoming[0]));
            incoming.Clear();
            existing.Clear();
        }

        return new Pairing(pairs, incoming, existing, incoming.Count > 0 && existing.Count > 0);
    }

    /// <summary>Whether two people of the same name share something that identifies
    /// one of them: a birthday, an e-mail address or a phone number.</summary>
    private static bool Shares(ExistingPerson e, NormalizedPerson p) =>
        (e.BirthMonth is not null && e.BirthDay is not null
            && e.BirthMonth == p.BirthMonth && e.BirthDay == p.BirthDay)
        || (e.Email is not null && string.Equals(e.Email, p.Email, StringComparison.OrdinalIgnoreCase))
        || (PhoneKey(e.Phone) is { Length: > 0 } phone && phone == PhoneKey(p.PhoneRaw));

    /// <summary>Somebody new in the file who shares an address, a number, or a birthday
    /// and a first name with somebody who has dropped out of it — most often one person
    /// whose surname changed. Offered for the user to confirm, never merged: two people
    /// can share a family e-mail address, and a guess here would hand one person's
    /// history to another.</summary>
    private static IReadOnlyList<PossibleRename> Renames(
        IReadOnlyList<NormalizedPerson> added, IReadOnlyList<ExistingPerson> missing)
    {
        if (added.Count == 0 || missing.Count == 0) return [];

        var byEmail = missing.Where(e => e.Email is not null)
            .ToLookup(e => e.Email!, StringComparer.OrdinalIgnoreCase);
        var byPhone = missing.Where(e => PhoneKey(e.Phone).Length > 0).ToLookup(e => PhoneKey(e.Phone));
        var byBirthday = missing.Where(e => e.BirthMonth is not null && e.BirthDay is not null)
            .ToLookup(e => (e.BirthMonth, e.BirthDay, TextFold.Fold(e.FirstName)));

        var renames = new List<PossibleRename>();
        foreach (var person in added)
        {
            var found = new HashSet<Guid>();
            void Offer(IEnumerable<ExistingPerson> who, string shared)
            {
                foreach (var e in who)
                    if (found.Add(e.Id)) renames.Add(new PossibleRename(e, person, shared));
            }

            if (person.Email is not null) Offer(byEmail[person.Email], "e-mail address");
            if (PhoneKey(person.PhoneRaw) is { Length: > 0 } phone) Offer(byPhone[phone], "phone number");
            if (person.BirthMonth is not null && person.BirthDay is not null)
                Offer(byBirthday[(person.BirthMonth, person.BirthDay, TextFold.Fold(person.FirstName))],
                    "first name and birthday");
        }
        return renames;
    }

    /// <summary>What a printed number is, ignoring how it was punctuated.</summary>
    private static string PhoneKey(string? printed) =>
        string.IsNullOrWhiteSpace(printed) ? "" : PhoneNumber.Key(printed);

    /// <summary>What this file would change about somebody already on record.
    ///
    /// Only the fields being imported are compared. A file with no e-mail column has
    /// not said anything about anyone's e-mail address, and an import from it must not
    /// blank the ones a file that did carry them recorded.</summary>
    private static IReadOnlyList<FieldChange> Diff(
        ExistingPerson e, NormalizedPerson p, ImportMapping mapping)
    {
        var changes = new List<FieldChange>();
        void Compare(ImportField field, string name, string? from, string? to, Func<string, string>? key = null)
        {
            // A file with no such column, or a cell nobody could read, has said nothing.
            if (!mapping.Carries(field) || !p.Said(field)) return;
            key ??= s => s;
            if (!string.Equals(key(from ?? ""), key(to ?? ""), StringComparison.OrdinalIgnoreCase))
                changes.Add(new FieldChange(name, from, to));
        }

        Compare(ImportField.Age, "Age",
            e.Age?.ToString(CultureInfo.InvariantCulture), p.Age?.ToString(CultureInfo.InvariantCulture));
        Compare(ImportField.Birthday, "Birthday",
            Birthday(e.BirthMonth, e.BirthDay), Birthday(p.BirthMonth, p.BirthDay));
        Compare(ImportField.Email, "Email", e.Email, p.Email);

        // The same number punctuated differently is not a change; a re-export that
        // writes "(435) 555-0100" for "435-555-0100" must not update everybody.
        Compare(ImportField.Phone, "Phone", e.Phone, p.PhoneRaw, PhoneKey);
        return changes;
    }

    private static string? Birthday(int? month, int? day) =>
        month is null || day is null ? null : $"{day} {Months[month.Value - 1]}";

    private static readonly string[] Months =
        ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
}
