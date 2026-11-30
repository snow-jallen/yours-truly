using Microsoft.EntityFrameworkCore;
using YoursTruly.App;
using YoursTruly.App.ViewModels;
using YoursTruly.Core.Import;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>The import, People and Changes screens driven through their view models:
/// the questions they ask before something cannot be taken back, and the ways back.</summary>
public sealed class ScreenFlowTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-flow-{Guid.NewGuid():N}");
    private static readonly DateOnly Today = new(2026, 9, 16);

    private sealed class NoFiles : IFilePicker { public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null); }
    private sealed class NoClipboard : IClipboardWriter { public Task CopyAsync(string t) => Task.CompletedTask; }

    private string In(string name) => Path.Combine(_folder, name);

    private (AppServices Services, SettingsStore Store) Start()
    {
        Directory.CreateDirectory(_folder);
        var services = AppServices.Start(In("soccer-team.db"), In("settings.json"));
        return (services, new SettingsStore(services.SettingsPath));
    }

    private static readonly ImportMapping NameOnly = new([new(0, "Name", ImportField.Name), new(1, "Email", ImportField.Email)]);

    /// <summary>Ten people imported from an earlier file, none of whom are in the roster.</summary>
    private static async Task SeedTenAsync(AppServices services)
    {
        await using var db = services.Db();
        var people = Enumerable.Range(0, 10)
            .Select(i => new NormalizedPerson($"Earlier{i:D2}", "Pat", $"Earlier{i:D2}, Pat", null, null, null,
                $"pat{i}@example.com", null, null, false, []))
            .ToList();
        var plan = ImportPlanner.Plan(people, [], NameOnly);
        await new ImportService(db).ApplyAsync(
            new ContactSheet([], [], 1, "earlier.csv", new string('a', 64)), plan, NameOnly, Today);
    }

    private async Task<ImportViewModel> RosterAsync(AppServices services, SettingsStore store)
    {
        var import = new ImportViewModel(services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
        var file = In("spring-roster.pdf");
        File.WriteAllBytes(file, SyntheticRoster.Table());
        await import.LoadAsync(file);
        return import;
    }

    [Fact]
    public Task A_file_missing_most_of_the_list_asks_before_marking_them_gone() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);

            var import = await RosterAsync(services, store);

            Assert.True(import.AskingAboutDeactivation);
            Assert.Equal("This file is missing 10 of the 10 people on ‘Soccer team’. Is it the whole list?",
                import.DeactivationQuestion);
            Assert.False(import.IsReady);

            // "No — it's a second list": nobody is marked, and the question goes.
            import.LeaveThemAloneCommand.Execute(null);
            Assert.False(import.MarkMissingInactive);
            Assert.False(import.AskingAboutDeactivation);
            Assert.True(import.IsReady);

            // Back on, and "Yes": then it can be applied, and is.
            import.MarkMissingInactive = true;
            Assert.False(import.IsReady);
            import.ConfirmDeactivationCommand.Execute(null);
            Assert.True(import.IsReady);
            await import.ApplyCommand.ExecuteAsync(null);

            await using var db = services.Db();
            Assert.Equal(10, await db.People.CountAsync(p => !p.IsActive));
            Assert.Contains("10 marked no longer listed", import.Done, StringComparison.Ordinal);
        });

    /// <summary>Replans run in the background; this waits for the one in flight.</summary>
    private static async Task SettledAsync(ImportViewModel import)
    {
        for (var i = 0; import.Replanning && i < 500; i++) await Task.Delay(10);
        Assert.False(import.Replanning);
    }

    /// <summary>"Yes, it is the whole list" was said about one list. Pointed at another,
    /// the question is the other list's and has to be asked again.</summary>
    [Fact]
    public Task A_yes_about_one_list_is_not_carried_over_to_another() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);
            var other = In("neighbours.db");
            File.Copy(In("soccer-team.db"), other);

            var import = await RosterAsync(services, store);
            Assert.True(import.AskingAboutDeactivation);
            import.ConfirmDeactivationCommand.Execute(null);
            Assert.True(import.IsReady);

            import.Target = new ListChoice("Neighbours", other);
            await SettledAsync(import);

            Assert.True(import.AskingAboutDeactivation);
            Assert.False(import.DeactivationConfirmed);
            Assert.False(import.IsReady);
            await import.ApplyCommand.ExecuteAsync(null);

            await using var db = AppDatabase.Open(other);
            Assert.Equal(0, await db.People.CountAsync(p => !p.IsActive));
        });

    /// <summary>A list that cannot be planned against leaves nothing to apply — least of
    /// all the plan for the list chosen before it.</summary>
    [Fact]
    public Task A_list_that_cannot_be_opened_leaves_nothing_to_import() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);
            var import = await RosterAsync(services, store);
            import.LeaveThemAloneCommand.Execute(null);
            await SettledAsync(import);
            Assert.True(import.IsReady);

            var broken = In("broken.db");
            File.WriteAllText(broken, "this is not a database, just some words in a file");
            import.Target = new ListChoice("Broken", broken);
            await SettledAsync(import);

            Assert.False(import.IsReady);
            Assert.True(import.Failed);
            Assert.StartsWith("‘Broken’ could not be opened", import.Status, StringComparison.Ordinal);
            Assert.DoesNotContain("SQLite", import.Status, StringComparison.OrdinalIgnoreCase);

            await import.ApplyCommand.ExecuteAsync(null);
            Assert.Equal("this is not a database, just some words in a file", File.ReadAllText(broken));
            await using var db = services.Db();
            Assert.Equal(10, await db.People.CountAsync());
        });

    /// <summary>The backup ApplyAsync takes is what makes an import undoable; People
    /// offers it, and taking it puts the list back exactly as it was.</summary>
    [Fact]
    public Task An_import_can_be_undone_from_the_people_screen() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);
            var import = await RosterAsync(services, store);
            import.LeaveThemAloneCommand.Execute(null);
            await import.ApplyCommand.ExecuteAsync(null);

            var people = new PeopleViewModel(services);
            await people.LoadAsync();
            Assert.Equal(13, people.Rows.Count);
            Assert.True(people.CanUndoImport);
            Assert.Equal("Just imported spring-roster.pdf.", people.UndoImportLine);

            people.StartUndoImportCommand.Execute(null);
            Assert.True(people.ConfirmingUndoImport);
            await people.UndoImportCommand.ExecuteAsync(null);

            Assert.Equal(10, people.Rows.Count);
            Assert.False(people.CanUndoImport);
            Assert.Contains("back exactly as it was", people.EditStatus, StringComparison.Ordinal);
        });

    /// <summary>Undoing an import puts back the whole list, and a send made after it is
    /// part of the list: the record of who was sent what, and the floor under the
    /// Gmail quota. So once anything has been sent, the import stays.</summary>
    [Fact]
    public Task An_import_is_not_undone_over_messages_sent_since() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);
            var import = await RosterAsync(services, store);
            import.LeaveThemAloneCommand.Execute(null);
            await import.ApplyCommand.ExecuteAsync(null);

            await using (var db = services.Db())
            {
                db.MessageBatches.Add(new Data.Entities.MessageBatch { Body = "Practice moved", AudienceDescription = "Everyone (13)" });
                await db.SaveChangesAsync();
            }

            var people = new PeopleViewModel(services);
            await people.LoadAsync();
            Assert.True(people.CanUndoImport);
            await people.UndoImportCommand.ExecuteAsync(null);

            Assert.Equal(13, people.Rows.Count);
            Assert.Contains("Messages have been sent since this import", people.Problem, StringComparison.Ordinal);
            Assert.False(people.CanUndoImport);
            await using var after = services.Db();
            Assert.Single(await after.MessageBatches.ToListAsync());
        });

    /// <summary>While a send runs it is writing to the list; putting the list back
    /// under it would lose what it writes.</summary>
    [Fact]
    public Task An_import_cannot_be_undone_while_a_send_runs() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            await SeedTenAsync(services);
            var import = await RosterAsync(services, store);
            import.LeaveThemAloneCommand.Execute(null);
            await import.ApplyCommand.ExecuteAsync(null);

            var people = new PeopleViewModel(services);
            await people.LoadAsync();
            Assert.True(people.CanUndoImport);

            people.Sending = true;
            Assert.False(people.CanUndoImport);
            await people.UndoImportCommand.ExecuteAsync(null);

            Assert.Equal(13, people.Rows.Count);
        });

    [Fact]
    public Task The_new_list_dialog_suggests_the_imported_files_name() =>
        Headless(() =>
        {
            Assert.Equal("spring-roster.db", ImportViewModel.SuggestedListName("spring-roster.pdf"));
            Assert.Equal("My list.db", ImportViewModel.SuggestedListName(""));
            return Task.CompletedTask;
        });

    [Fact]
    public Task A_spreadsheet_is_not_described_in_pages() =>
        Headless(async () =>
        {
            var (services, store) = Start();
            var import = new ImportViewModel(services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
            var file = In("roster.csv");
            File.WriteAllText(file, "Name,Email\nAshgrove Adelaide,a@example.com\nBellweather Horatio,h@example.com\n");

            await import.LoadAsync(file);

            Assert.DoesNotContain("page", import.FileDetail, StringComparison.Ordinal);
            Assert.StartsWith("2 rows", import.FileDetail, StringComparison.Ordinal);
        });

    [Fact]
    public Task Somebody_added_by_hand_can_be_taken_off_and_found_again() =>
        Headless(async () =>
        {
            var (services, _) = Start();
            await using (var db = services.Db())
                await new DirectoryService(db).AddPersonAsync("Winslade", "Verity", null, null, null, Today);

            var people = new PeopleViewModel(services);
            await people.LoadAsync();
            people.Rows[0].EditCommand.Execute(null);
            var editor = Assert.IsType<PersonEditor>(people.Editing);
            Assert.True(editor.CanRename);
            Assert.True(editor.CanTakeOff);

            await editor.TakeOffCommand.ExecuteAsync(null);
            Assert.Empty(people.Rows);
            Assert.Equal("1 person no longer listed is hidden.", people.HiddenNote);

            people.ShowNotListed = true;
            var row = Assert.Single(people.Rows);
            Assert.True(row.NotListed);
            row.EditCommand.Execute(null);
            await people.Editing!.PutBackCommand.ExecuteAsync(null);
            people.ShowNotListed = false;
            Assert.Single(people.Rows);
        });

    [Fact]
    public Task A_mistyped_email_is_caught_before_it_is_saved() =>
        Headless(async () =>
        {
            var (services, _) = Start();
            var people = new PeopleViewModel(services);
            await people.LoadAsync();
            people.AddPersonCommand.Execute(null);
            var editor = people.Editing!;
            editor.LastName = "Winslade";
            editor.Email = "verity.example.com";

            await editor.SaveCommand.ExecuteAsync(null);

            Assert.True(editor.HasEmailProblem);
            Assert.NotNull(people.Editing);
            Assert.Contains("fix what is marked", editor.Status, StringComparison.Ordinal);
        });

    [Fact]
    public Task A_tick_off_on_changes_can_be_undone() =>
        Headless(async () =>
        {
            var (services, _) = Start();
            await using (var db = services.Db())
                await new DirectoryService(db).AddPersonAsync("Winslade", "Verity", "v@example.com", null, null, Today);

            var changes = new ChangesViewModel(services, new NoClipboard()) { UndoFor = TimeSpan.FromMinutes(1) };
            await changes.LoadAsync();
            await changes.Rows[0].DoneCommand.ExecuteAsync(null);
            Assert.Empty(changes.Rows);
            Assert.True(changes.CanUndo);

            await changes.UndoCommand.ExecuteAsync(null);
            Assert.Single(changes.Rows);
            Assert.False(changes.CanUndo);
        });

    /// <summary>See UserInterfaceTests.InWindow for why this returns a value.</summary>
    private static Task Headless(Func<Task> body)
    {
        Func<Task<int>> action = async () => { await body(); return 0; };
        return HeadlessApp.Session.Value.Dispatch(action, CancellationToken.None);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a temp folder left behind harms nothing */ }
    }
}
