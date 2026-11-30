using YoursTruly.Core.Domain;
using YoursTruly.Core.Import;
using YoursTruly.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace YoursTruly.Data;

/// <summary>Reads a file, works out what it would change, and — only when asked —
/// applies it in one transaction.</summary>
public sealed class ImportService(AppDbContext db)
{
    /// <summary>Opens a file and reads it. What its columns mean is not decided here:
    /// the import screen shows the app's guess and the user has the last word.</summary>
    public static ContactSheet Read(string path) => ContactSheetReader.Read(path);

    public async Task<ImportPlan> PlanAsync(
        ContactSheet sheet,
        ImportMapping mapping,
        bool deactivateMissing = true,
        string? areaCode = null,
        CancellationToken cancellation = default)
    {
        var everybody = Normalizer.Everybody(sheet, mapping, areaCode);
        var incoming = everybody.Where(p => p.IsNamed).ToList();
        var existing = await DirectoryService.ExistingPeople(db).ToListAsync(cancellation);
        return ImportPlanner.Plan(incoming, existing, mapping, deactivateMissing) with
        {
            Unnamed = Normalizer.Unnamed(everybody),
        };
    }

    /// <summary>Writes the plan. Everything lands or nothing does.</summary>
    public async Task<ImportRun> ApplyAsync(
        ContactSheet sheet, ImportPlan plan, ImportMapping mapping, DateOnly today,
        CancellationToken cancellation = default)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellation);

        var run = new ImportRun
        {
            FileName = sheet.FileName,
            Sha256 = sheet.Sha256,
            PageCount = sheet.PageCount,
            RowCount = sheet.Rows.Count,
            AddedCount = plan.Added.Count,
            UpdatedCount = plan.Updated.Count,
            DeactivatedCount = plan.Deactivated.Count,
            ReactivatedCount = plan.Reactivated.Count,
            UnchangedCount = plan.Unchanged,
        };
        db.ImportRuns.Add(run);

        // Group memberships the file asks for, collected as people are written and put
        // in at the end — a person added in this same transaction has no row to join to
        // until SaveChanges, and a group named by a hundred rows should be looked up once.
        var joining = new Dictionary<string, List<Guid>>(StringComparer.OrdinalIgnoreCase);
        void Join(Guid personId, NormalizedPerson incoming)
        {
            foreach (var name in incoming.Groups)
            {
                if (!joining.TryGetValue(name, out var members)) joining[name] = members = [];
                members.Add(personId);
            }
        }

        foreach (var incoming in plan.Added)
        {
            var person = new Person
            {
                LastName = incoming.LastName,
                FirstName = incoming.FirstName,
                DisplayName = incoming.DisplayName,
                FirstSeenOn = today,
                LastSeenOn = today,
            };
            ApplyFields(person, incoming, mapping, today);
            db.People.Add(person);
            run.Changes.Add(new PersonChange { PersonId = person.Id, Kind = ChangeKind.Added });
            SyncContact(person, incoming, mapping, today);
            Join(person.Id, incoming);
        }

        foreach (var update in plan.Updated)
        {
            var person = await LoadAsync(update.Existing.Id, cancellation);
            ApplyFields(person, update.Incoming, mapping, today);
            person.LastSeenOn = today;
            foreach (var change in update.Changes)
                run.Changes.Add(new PersonChange
                {
                    PersonId = person.Id,
                    Kind = ChangeKind.Updated,
                    Field = change.Field,
                    OldValue = change.From,
                    NewValue = change.To,
                });
            SyncContact(person, update.Incoming, mapping, today);
            Join(person.Id, update.Incoming);
        }

        foreach (var returning in plan.Reactivated)
        {
            var person = await LoadAsync(returning.Existing.Id, cancellation);
            person.IsActive = true;
            person.DeactivatedOn = null;
            person.LastSeenOn = today;
            ApplyFields(person, returning.Incoming, mapping, today);
            run.Changes.Add(new PersonChange { PersonId = person.Id, Kind = ChangeKind.Reactivated });
            SyncContact(person, returning.Incoming, mapping, today);
            Join(person.Id, returning.Incoming);
        }

        foreach (var gone in plan.Deactivated)
        {
            var person = await LoadAsync(gone.Id, cancellation);
            person.IsActive = false;
            person.DeactivatedOn = today;
            person.UpdatedAt = DateTimeOffset.UtcNow;
            run.Changes.Add(new PersonChange { PersonId = person.Id, Kind = ChangeKind.Deactivated });
        }

        await db.SaveChangesAsync(cancellation);

        // An import only ever adds someone to a group. Taking anybody out is the one
        // thing it must not do: the groups are full of people put there by hand, and a
        // file that happens not to mention them is not an instruction to remove them.
        var groups = new GroupService(db);
        foreach (var (name, members) in joining)
            await groups.SaveMembersAsync(name, members, cancellation);

        await transaction.CommitAsync(cancellation);
        return run;
    }

    private Task<Person> LoadAsync(Guid id, CancellationToken cancellation) =>
        db.People.Include(p => p.ContactPoints).FirstAsync(p => p.Id == id, cancellation);

    /// <summary>Copies the fields this file is being imported for. Chosen channels and
    /// notes are untouched by design, and so is any field the mapping does not carry:
    /// the file has said nothing about them, and silence is not an instruction to blank
    /// them.</summary>
    private static void ApplyFields(
        Person person, NormalizedPerson incoming, ImportMapping mapping, DateOnly today)
    {
        // A cell that held something unreadable has said nothing either.
        bool Owns(ImportField field) => mapping.Carries(field) && incoming.Said(field);

        person.DisplayName = incoming.DisplayName;
        if (Owns(ImportField.Age)) person.Age = incoming.Age;
        if (Owns(ImportField.Birthday))
        {
            person.BirthMonth = incoming.BirthMonth;
            person.BirthDay = incoming.BirthDay;
        }
        if (Owns(ImportField.Email)) person.ImportedEmail = incoming.Email;
        if (Owns(ImportField.Phone)) person.ImportedPhone = incoming.PhoneRaw;

        person.LastSeenOn = today;
        person.UpdatedAt = DateTimeOffset.UtcNow;

        // A file carries them now, so their absence from the next one means something.
        person.Source = PersonSource.Imported;
    }

    /// <summary>Keeps the contact points in step with what the file printed. A value
    /// somebody typed in that now appears in a file is marked as seen rather than
    /// duplicated. The person must have been loaded with their contact points.</summary>
    private static void SyncContact(
        Person person, NormalizedPerson incoming, ImportMapping mapping, DateOnly today)
    {
        if (mapping.Carries(ImportField.Email) && incoming.Said(ImportField.Email))
            Upsert(person, ContactKind.Email, incoming.Email, Normalize(incoming.Email), false, today);
        if (mapping.Carries(ImportField.Phone) && incoming.Said(ImportField.Phone))
            Upsert(person, ContactKind.Phone, incoming.PhoneRaw, incoming.PhoneE164,
                incoming.AreaCodeAssumed, today);
    }

    /// <summary>Makes what the file says now the imported value that is used.
    ///
    /// The file owns its own values and nothing else. Every imported value it no longer
    /// prints stops being used — including when it prints nothing, which is how a blank
    /// cell in a column the file does carry clears an address. The value it does print
    /// is used, unless somebody typed one in by hand and chose it: that still wins.
    /// A detail typed in by hand is never changed here beyond being marked as seen,
    /// which is what takes it off the Changes since import list.</summary>
    private static void Upsert(
        Person person, ContactKind kind, string? value, string? normalized,
        bool areaCodeAssumed, DateOnly today)
    {
        var points = person.ContactPoints.Where(c => c.Kind == kind).ToList();
        var key = normalized ?? value;
        var match = key is null
            ? null
            : points.FirstOrDefault(c =>
                string.Equals(c.Normalized ?? c.Value, key, StringComparison.OrdinalIgnoreCase));

        foreach (var stale in points.Where(c => c.Source == ContactSource.Imported && c != match))
            stale.IsPreferred = false;

        if (value is null) return;

        var handTypedChosen = points.Any(c => c.Source == ContactSource.Local && c.IsPreferred);

        if (match is not null)
        {
            match.LastSeenInImportOn = today;
            if (match.Source == ContactSource.Imported)
            {
                match.Value = value;
                match.Normalized = normalized;
                match.AreaCodeAssumed = areaCodeAssumed;
                match.IsPreferred = !handTypedChosen;
            }
            return;
        }

        person.ContactPoints.Add(new ContactPoint
        {
            PersonId = person.Id,
            Kind = kind,
            Source = ContactSource.Imported,
            Value = value,
            Normalized = normalized,
            AreaCodeAssumed = areaCodeAssumed,
            AddedOn = today,
            LastSeenInImportOn = today,
            IsPreferred = !handTypedChosen,
        });
    }

    private static string? Normalize(string? email) => email?.Trim().ToLowerInvariant();
}
