using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Data.Entities;

namespace YoursTruly.Tests;

/// <summary>Lists made by older versions of the app, brought up to date.
///
/// A migration that only adds tables cannot hurt anybody. One that rewrites what is in
/// them can, and the only way to know it does what it says is to run it over a file
/// that has the old shape with the old values in it — which is what somebody upgrading
/// actually has. Each test here builds such a file with raw SQL at an old migration and
/// opens it the way the app does.</summary>
public sealed class MigrationUpgradeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-upgrade-{Guid.NewGuid():N}");

    public MigrationUpgradeTests() => Directory.CreateDirectory(_folder);

    private string In(string name) => Path.Combine(_folder, name);

    private static IReadOnlyList<string> AllMigrations()
    {
        using var db = new AppDbContext(AppDatabase.Options(":memory:"));
        return db.Database.GetMigrations().ToList();
    }

    private static string Named(string suffix) =>
        AllMigrations().Single(m => m.EndsWith("_" + suffix, StringComparison.Ordinal));

    /// <summary>A file at an old migration, as an older version of the app left it.</summary>
    private static void MigrateTo(string path, string migration)
    {
        using var db = AppDatabase.Open(path);
        db.GetService<IMigrator>().Migrate(migration);
    }

    private static void Run(string path, string sql)
    {
        using var connection = new SqliteConnection(AppDatabase.ConnectionString(path));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private const string Ada = "6F1B2C3D-0000-4000-8000-000000000001";
    private const string Bo = "6F1B2C3D-0000-4000-8000-000000000002";

    public static TheoryData<string> OlderMigrations()
    {
        var data = new TheoryData<string>();
        foreach (var m in AllMigrations().SkipLast(1)) data.Add(m);
        return data;
    }

    [Theory]
    [MemberData(nameof(OlderMigrations))]
    public void A_list_from_any_earlier_version_opens_and_is_copied_before_it_changes(string migration)
    {
        var path = In("old.db");
        MigrateTo(path, migration);

        var prepared = AppDatabase.Prepare(path, DateTimeOffset.Now);

        using var db = AppDatabase.Open(path);
        Assert.Empty(db.Database.GetPendingMigrations());
        Assert.NotNull(prepared.BackupBeforeUpgrade);
        Assert.True(File.Exists(prepared.BackupBeforeUpgrade));
        Assert.Contains(".before-" + AllMigrations()[^1], prepared.BackupBeforeUpgrade, StringComparison.Ordinal);

        // The copy is the list as it was, still at the old migration.
        using var copy = AppDatabase.Open(prepared.BackupBeforeUpgrade!);
        Assert.Equal(migration, copy.Database.GetAppliedMigrations().Last());
    }

    [Fact]
    public void A_list_already_up_to_date_is_not_copied()
    {
        var path = In("current.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);

        var again = AppDatabase.Prepare(path, DateTimeOffset.Now);

        Assert.Null(again.BackupBeforeUpgrade);
        Assert.False(Directory.Exists(Path.Combine(_folder, "backups"))
                     && Directory.EnumerateFiles(Path.Combine(_folder, "backups")).Any());
    }

    [Fact]
    public async Task A_list_from_before_several_channels_keeps_its_people_and_what_they_chose()
    {
        var path = In("groups-era.db");
        MigrateTo(path, Named("Groups"));

        Run(path, $"""
            INSERT INTO People (Id, LastName, FirstName, DisplayName, Ward, Age, BirthMonth, BirthDay,
                Address, LcrEmail, LcrPhone, PreferredChannel, Notes, IsActive, DeactivatedOn,
                FirstSeenOn, LastSeenOn, CreatedAt, UpdatedAt, Source)
            VALUES
              ('{Ada}', 'Ashgrove', 'Ada', 'Ashgrove, Ada', 'Alder 2nd', 41, 3, 4,
                '1 Example Lane', 'ada@example.com', '+14355550101', 'text', 'Prefers evenings', 1, NULL,
                '2026-09-01', '2026-09-20', '2026-09-01 10:00:00', '2026-09-20 10:00:00', 'Lcr'),
              ('{Bo}', 'Birchwood', 'Bo', 'Birchwood, Bo', NULL, NULL, NULL, NULL,
                NULL, NULL, NULL, 'none', NULL, 1, NULL,
                '2026-09-05', '2026-09-05', '2026-09-05 10:00:00', '2026-09-05 10:00:00', 'Local');

            INSERT INTO ContactPoints (Id, PersonId, Kind, Source, Value, Normalized, AreaCodeAssumed,
                Label, IsPreferred, AddedOn, LastSeenInLcrOn, EnteredInLcrOn)
            VALUES
              ('7A000000-0000-4000-8000-000000000001', '{Ada}', 'Email', 'Lcr', 'ada@example.com',
                'ada@example.com', 0, NULL, 1, '2026-09-01', '2026-09-20', NULL),
              ('7A000000-0000-4000-8000-000000000002', '{Ada}', 'Phone', 'Local', '435-555-0199',
                '+14355550199', 0, 'cell', 0, '2026-09-10', NULL, '2026-09-15'),
              ('7A000000-0000-4000-8000-000000000003', '{Ada}', 'Address', 'Lcr', '1 Example Lane',
                NULL, 0, NULL, 0, '2026-09-01', '2026-09-20', NULL);
            """);

        AppDatabase.Prepare(path, DateTimeOffset.Now);

        await using var db = AppDatabase.Open(path);
        var ada = await db.People.Include(p => p.ContactPoints).SingleAsync(p => p.Id == Guid.Parse(Ada));
        var bo = await db.People.SingleAsync(p => p.Id == Guid.Parse(Bo));

        // Named after what it is now, not after the system the files used to come from.
        Assert.Equal(PersonSource.Imported, ada.Source);
        Assert.Equal(PersonSource.Local, bo.Source);
        Assert.Equal("ada@example.com", ada.ImportedEmail);
        Assert.Equal("+14355550101", ada.ImportedPhone);
        Assert.Equal("Prefers evenings", ada.Notes);

        // The one channel each person had is the set holding it; "none" is the empty set.
        Assert.Equal(ChannelSet.Of(Channel.Text), ada.PreferredChannels);
        Assert.Equal(ChannelSet.None, bo.PreferredChannels);

        // Postal addresses are gone; e-mail and phone are kept, with their provenance.
        Assert.Equal(2, ada.ContactPoints.Count);
        Assert.DoesNotContain(ada.ContactPoints, c => c.Value == "1 Example Lane");
        var email = ada.ContactPoints.Single(c => c.Kind == ContactKind.Email);
        Assert.Equal(ContactSource.Imported, email.Source);
        Assert.Equal(new DateOnly(2026, 9, 20), email.LastSeenInImportOn);
        var phone = ada.ContactPoints.Single(c => c.Kind == ContactKind.Phone);
        Assert.Equal(ContactSource.Local, phone.Source);
        Assert.Equal(new DateOnly(2026, 9, 15), phone.CopiedBackOn);
    }

    [Fact]
    public async Task A_list_from_the_first_version_opens_with_its_people_readable()
    {
        var path = In("first.db");
        MigrateTo(path, Named("InitialSchema"));

        Run(path, $"""
            INSERT INTO People (Id, LastName, FirstName, DisplayName, Ward, Age, BirthMonth, BirthDay,
                Address, LcrEmail, LcrPhone, PreferredChannel, Notes, IsActive, DeactivatedOn,
                FirstSeenOn, LastSeenOn, CreatedAt, UpdatedAt)
            VALUES ('{Ada}', 'Ashgrove', 'Ada', 'Ashgrove, Ada', NULL, NULL, NULL, NULL,
                NULL, 'ada@example.com', NULL, 'email', NULL, 1, NULL,
                '2026-09-01', '2026-09-01', '2026-09-01 10:00:00', '2026-09-01 10:00:00');
            """);

        AppDatabase.Prepare(path, DateTimeOffset.Now);

        await using var db = AppDatabase.Open(path);
        var ada = await db.People.SingleAsync();
        Assert.Equal(ChannelSet.Of(Channel.Email), ada.PreferredChannels);
        // Every person in a list that old came from a file: typing people in came later.
        Assert.Equal(PersonSource.Imported, ada.Source);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
