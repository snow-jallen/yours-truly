namespace YoursTruly.Core.Import;

/// <summary>A person already in the database, reduced to the fields an import can
/// touch. Chosen channels, notes and locally-added contact details are deliberately
/// absent: an import must never be able to change them.</summary>
public sealed record ExistingPerson(
    Guid Id,
    string LastName,
    string FirstName,
    int? BirthMonth,
    int? BirthDay,
    int? Age,
    string? Email,
    string? Phone,
    bool IsActive)
{
    /// <summary>True for somebody added by hand, who will never be in an imported file.
    /// Their absence from one says nothing, so an import must leave them alone.</summary>
    public bool AddedByHand { get; init; }
}

public sealed record FieldChange(string Field, string? From, string? To);

public sealed record PersonUpdate(
    ExistingPerson Existing, NormalizedPerson Incoming, IReadOnlyList<FieldChange> Changes);

public sealed record PersonReturn(ExistingPerson Existing, NormalizedPerson Incoming);

/// <summary>Somebody in the file matched to somebody on record, with nothing to change.
/// Still written to: they are marked as seen, and put into any group the file names.</summary>
public sealed record PersonMatch(ExistingPerson Existing, NormalizedPerson Incoming);

/// <summary>People of one name who could not be told apart: more than one in the file,
/// or on record, or both, with no birthday, address or number to pair them by. None of
/// them is changed, added or marked as gone — a guess would give one person's details
/// to another — and the screen lists them so the user can make them distinguishable.</summary>
public sealed record AmbiguousMatch(
    string Name, IReadOnlyList<NormalizedPerson> Incoming, IReadOnlyList<ExistingPerson> Existing);

/// <summary>Somebody new in the file who shares a detail with somebody who has dropped
/// out of it — often one person whose surname changed. A hint for the user to confirm,
/// never acted on. <see cref="Shared"/> says what they have in common, in words for the
/// screen: "e-mail address", "phone number", "first name and birthday".</summary>
public sealed record PossibleRename(ExistingPerson Existing, NormalizedPerson Incoming, string Shared);

/// <summary>What an import would do, worked out before anything is written.</summary>
public sealed record ImportPlan(
    IReadOnlyList<NormalizedPerson> Added,
    IReadOnlyList<PersonUpdate> Updated,
    IReadOnlyList<ExistingPerson> Deactivated,
    IReadOnlyList<PersonReturn> Reactivated,
    IReadOnlyList<PersonMatch> UnchangedPeople,
    IReadOnlyList<string> Groups)
{
    public int Unchanged => UnchangedPeople.Count;

    public int TotalInFile =>
        Added.Count + Updated.Count + Reactivated.Count + Unchanged + Ambiguous.Sum(a => a.Incoming.Count);

    /// <summary>Names that belong to more than one person and could not be paired up.
    /// Nobody in these is touched; see <see cref="AmbiguousMatch"/>.</summary>
    public IReadOnlyList<AmbiguousMatch> Ambiguous { get; init; } = [];

    /// <summary>New people who may be somebody already on record under another name.
    /// Shown, not acted on; see <see cref="PossibleRename"/>.</summary>
    public IReadOnlyList<PossibleRename> PossiblyRenamed { get; init; } = [];

    /// <summary>Rows that were the same person listed again — in a second team, say —
    /// and were taken as one person in each of the groups.</summary>
    public int MergedRows { get; init; }

    /// <summary>How many people were on the list, not counting anyone added by hand,
    /// before this file. For saying "this would mark 140 of 150 as no longer listed".</summary>
    public int ListedBefore { get; init; }

    /// <summary>True when this would mark people as no longer listed although the file
    /// has nobody in it, or fewer than a fifth of the list turned up in it. That is far
    /// more often the wrong file or the wrong list than a real departure, so applying it
    /// is refused until <see cref="DeactivationConfirmed"/> is set — the screen asks.
    /// Turning off "mark people missing from the file" avoids the question.</summary>
    public bool WouldDeactivateMostOfTheList { get; init; }

    /// <summary>The user has seen <see cref="WouldDeactivateMostOfTheList"/> and said to
    /// go ahead. Set with <c>plan with { DeactivationConfirmed = true }</c>.</summary>
    public bool DeactivationConfirmed { get; init; }

    /// <summary>People the file can reach but could not name, who are therefore not in
    /// any of the lists above. Almost always a sign the file was read wrongly rather
    /// than a sign about the file — see <see cref="Normalizer.Unnamed(IEnumerable{NormalizedPerson})"/>.</summary>
    public int Unnamed { get; init; }

    /// <summary>How many people had a cell in each column that held something but could
    /// not be read — "N/A" as an e-mail, "spring" as a birthday. Those cells are left
    /// alone rather than clearing what is on record; this is how many to say so about.
    /// A field absent from the dictionary had none.</summary>
    public IReadOnlyDictionary<ImportField, int> Unreadable { get; init; } =
        new Dictionary<ImportField, int>();

    /// <summary>How many people's e-mail cell held more than one address. The first is
    /// used; the screen should say how many had others.</summary>
    public int SeveralEmails { get; init; }
}
