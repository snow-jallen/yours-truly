using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using YoursTruly.App;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>Opening a file as a list, when the file is not what it should be — and
/// what opening one must never do to it.</summary>
public sealed class ListOpeningTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-open-{Guid.NewGuid():N}");
    private readonly string _settings;

    public ListOpeningTests()
    {
        Directory.CreateDirectory(_folder);
        _settings = In("settings.json");
    }

    private string In(string name) => Path.Combine(_folder, name);

    private void Remember(string path, string name) =>
        new SettingsStore(_settings).Save(new AppSettings
        {
            DatabasePath = path,
            Lists = [new SavedList(name, path)],
        });

    private static void Sql(string path, string sql)
    {
        using var connection = new SqliteConnection(AppDatabase.ConnectionString(path));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Tables(string path)
    {
        using var connection = new SqliteConnection(AppDatabase.ConnectionString(path, readOnly: true));
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;";
        using var reader = command.ExecuteReader();
        var names = new List<string>();
        while (reader.Read()) names.Add(reader.GetString(0));
        return names;
    }

    [Fact]
    public void A_remembered_list_that_will_not_open_leaves_the_app_starting_and_says_why()
    {
        var broken = In("soccer-team.db");
        File.WriteAllText(broken, "this was never a database, whatever its name says");
        Remember(broken, "Soccer team");

        var services = AppServices.Start(settingsPath: _settings);

        Assert.False(services.HasList);
        Assert.NotNull(services.OpenProblem);
        Assert.StartsWith("“Soccer team” could not be opened.", services.OpenProblem, StringComparison.Ordinal);
        Assert.EndsWith("Open another list or import a file.", services.OpenProblem, StringComparison.Ordinal);
        // Left exactly as it was.
        Assert.Equal("this was never a database, whatever its name says", File.ReadAllText(broken));
    }

    [Fact]
    public void A_remembered_list_that_has_gone_says_so_and_makes_nothing()
    {
        var gone = In("neighbours.db");
        Remember(gone, "Neighbours");

        var services = AppServices.Start(settingsPath: _settings);

        Assert.False(services.HasList);
        Assert.Contains("“Neighbours” is not where it was", services.OpenProblem, StringComparison.Ordinal);
        Assert.False(File.Exists(gone));
    }

    [Fact]
    public void A_fresh_install_has_nothing_to_complain_about()
    {
        var services = AppServices.Start(settingsPath: _settings);

        Assert.Null(services.OpenProblem);
    }

    [Fact]
    public void A_list_from_a_newer_version_is_refused_and_left_alone()
    {
        var path = In("future.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        Sql(path, "INSERT INTO __EFMigrationsHistory (MigrationId, ProductVersion) VALUES ('29990101000000_FromTheFuture', '99.0.0');");
        var before = File.ReadAllBytes(path);

        var refused = Assert.Throws<ListOpenException>(() => AppDatabase.Prepare(path, DateTimeOffset.Now));

        Assert.Equal(
            "This list was made by a newer Yours Truly. Update Yours Truly, then open it again.",
            refused.Message);
        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void Another_programs_database_is_refused_without_adding_tables_to_it()
    {
        var path = In("photos.db");
        Sql(path, "CREATE TABLE Albums (Name TEXT NOT NULL); INSERT INTO Albums VALUES ('Holiday');");

        var refused = Assert.Throws<ListOpenException>(() => AppDatabase.Prepare(path, DateTimeOffset.Now));

        Assert.Contains("another program", refused.Message, StringComparison.Ordinal);
        Assert.Equal(["Albums"], Tables(path));
    }

    [Fact]
    public void A_file_that_is_not_a_database_is_explained_in_words()
    {
        var path = In("notes.db");
        File.WriteAllText(path, "shopping: eggs, milk, a new kettle");

        var refused = Assert.Throws<ListOpenException>(() => AppDatabase.Prepare(path, DateTimeOffset.Now));

        Assert.Contains("not a Yours Truly list", refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("SQLite", refused.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Planning_an_import_into_a_new_list_makes_no_file()
    {
        var services = AppServices.Start(settingsPath: _settings);
        var target = Path.Combine(_folder, "lists", "not-yet.db");

        await using (var db = await services.ForPlanningAsync(target))
            Assert.Empty(await db.People.ToListAsync());

        Assert.False(File.Exists(target));
        Assert.False(Directory.Exists(Path.GetDirectoryName(target)));
    }

    [Fact]
    public async Task Planning_against_an_existing_list_reads_it_without_writing_to_it()
    {
        var path = In("team.db");
        var services = AppServices.Start(path, _settings);
        await using (var db = services.Db())
            await new DirectoryService(db).AddPersonAsync("Ashgrove", "Ada", null, "555-0150", null, AppServices.Today);
        var before = File.ReadAllBytes(path);

        for (var i = 0; i < 2; i++)
        {
            await using var db = await services.ForPlanningAsync(path);
            Assert.Single(await db.People.ToListAsync());
            await Assert.ThrowsAnyAsync<Exception>(() => db.Database.ExecuteSqlRawAsync("DELETE FROM People;"));
        }

        Assert.Equal(before, File.ReadAllBytes(path));
    }

    [Fact]
    public void A_list_switched_away_from_can_be_moved_straight_away()
    {
        // A pooled connection used to keep the old file open after every context on it
        // was disposed, so on Windows it could not be moved, renamed or deleted until
        // the app quit.
        var first = In("first.db");
        var services = AppServices.Start(first, _settings);
        using (var db = services.Db()) _ = db.People.Count();

        services.SwitchTo(In("second.db"));
        File.Move(first, In("first-moved.db"));

        Assert.True(File.Exists(In("first-moved.db")));
    }

    [Fact]
    public void A_folder_with_awkward_characters_in_its_name_still_opens_the_file_it_names()
    {
        var path = Path.Combine(_folder, "Team; Mode=ReadOnly", "list.db");

        AppDatabase.Prepare(path, DateTimeOffset.Now);

        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task A_backup_is_a_whole_copy_and_says_where_it_went()
    {
        var path = In("team.db");
        var services = AppServices.Start(path, _settings);
        await using (var db = services.Db())
            await new DirectoryService(db).AddPersonAsync("Ashgrove", "Ada", null, "555-0150", null, AppServices.Today);

        var copy = AppDatabase.BackUp(path, DateTimeOffset.Now);

        Assert.True(Path.IsPathFullyQualified(copy));
        Assert.Equal(Path.Combine(_folder, "backups"), Path.GetDirectoryName(copy));
        await using var backup = AppDatabase.Open(copy);
        Assert.Single(await backup.People.ToListAsync());
    }

    [Fact]
    public void Only_the_newest_few_backups_are_kept()
    {
        var path = In("team.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        var start = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

        var made = Enumerable.Range(0, AppDatabase.BackupsKept + 3)
            .Select(i => AppDatabase.BackUp(path, start.AddDays(i)))
            .ToList();

        var left = Directory.GetFiles(Path.Combine(_folder, "backups")).Order().ToList();
        Assert.Equal(made.TakeLast(AppDatabase.BackupsKept).Order(), left);
    }

    [Fact]
    public void Two_backups_in_the_same_second_are_both_kept()
    {
        var path = In("team.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        var now = new DateTimeOffset(2026, 10, 1, 9, 0, 0, TimeSpan.Zero);

        var first = AppDatabase.BackUp(path, now);
        var second = AppDatabase.BackUp(path, now);

        Assert.NotEqual(first, second);
        Assert.True(File.Exists(first));
        Assert.True(File.Exists(second));
    }

    [Fact]
    public async Task A_backup_is_not_restored_over_messages_sent_since_it_was_taken()
    {
        var path = In("team.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        var backup = AppDatabase.BackUp(path, DateTimeOffset.Now);

        await using (var db = AppDatabase.Open(path))
        {
            db.MessageBatches.Add(new Data.Entities.MessageBatch { Body = "Practice moved", AudienceDescription = "Everyone (0)" });
            await db.SaveChangesAsync();
        }

        var refused = Assert.Throws<RestoreRefusedException>(() => AppDatabase.RestoreFrom(backup, path));
        Assert.Equal("Messages have been sent since this import, so undoing it would erase their record.", refused.Message);
        await using var after = AppDatabase.Open(path);
        Assert.Single(await after.MessageBatches.ToListAsync());
    }

    [Fact]
    public void Opening_another_list_takes_back_the_offer_to_undo_an_import()
    {
        var path = In("team.db");
        var services = AppServices.Start(path, _settings);
        services.LastImport = new App.ViewModels.ImportUndo(path, "Team", In("backups/team.db"), "roster.csv");

        services.SwitchTo(path);
        Assert.NotNull(services.LastImport);

        services.SwitchTo(In("neighbours.db"));
        Assert.Null(services.LastImport);
    }

    [UnixOnlyFact("file modes are a Unix idea; Windows uses the profile's ACLs")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_list_and_its_backups_are_for_their_owner_only()
    {

        var path = In("team.db");
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        var copy = AppDatabase.BackUp(path, DateTimeOffset.Now);

        var file = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        Assert.Equal(file, File.GetUnixFileMode(path));
        Assert.Equal(file, File.GetUnixFileMode(copy));
        Assert.Equal(file | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.GetDirectoryName(copy)!));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
