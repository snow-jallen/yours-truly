using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YoursTruly.App;
using YoursTruly.App.ViewModels;
using YoursTruly.App.Views;
using YoursTruly.Core.Domain;
using YoursTruly.Core.Import;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;
using Microsoft.EntityFrameworkCore;

namespace YoursTruly.Tests;

/// <summary>Builds the real window against a real database, with no screen attached.
///
/// A view model compiles whatever its XAML says, so a mistyped binding, a resource that
/// does not exist or a template bound to the wrong type is invisible until someone opens
/// the app. These walk every screen and would have caught each of those.</summary>
public sealed class UserInterfaceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-ui-{Guid.NewGuid():N}");

    private sealed class NoFiles : IFilePicker
    {
        public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null);
    }

    private sealed class NoClipboard : IClipboardWriter
    {
        public Task CopyAsync(string text) => Task.CompletedTask;
    }

    /// <summary>Stands in for GitHub. The real one reaches the network, which a test
    /// must not do — and a check that quietly succeeded because the machine was
    /// offline would prove nothing.</summary>
    private sealed class FakeUpdates : IUpdates
    {
        public bool Installed { get; init; } = true;

        /// <summary>The version GitHub is pretending to offer; null means up to date.</summary>
        public string? Offers { get; init; }

        public Exception? Fails { get; init; }

        public int Checks { get; private set; }
        public int Downloads { get; private set; }
        public int Restarts { get; private set; }

        public Task<UpdateState> CheckAsync()
        {
            Checks++;
            if (Fails is not null) throw Fails;
            return Task.FromResult(Offers is null
                ? new UpdateState("Yours Truly is up to date.")
                : new UpdateState($"Version {Offers} is available.", Version: Offers));
        }

        public Task<UpdateState> DownloadAsync(IProgress<int>? progress = null)
        {
            Downloads++;
            if (Fails is not null) throw Fails;
            return Task.FromResult(new UpdateState($"Version {Offers} is ready.", UpdateReady: true, Version: Offers));
        }

        public void ApplyAndRestart() => Restarts++;
    }

    /// <summary>Whether a control would actually be on screen. A control's own
    /// IsVisible says nothing about whether an ancestor is collapsed, so asserting on
    /// it alone quietly passes for something nobody can see.</summary>
    private static bool OnScreen(Visual control) =>
        control is Control { IsVisible: true }
        && control.GetVisualAncestors().OfType<Control>().All(a => a.IsVisible);

    /// <summary>An import screen aimed at a real list, built directly so a test can
    /// drive it without going through the file picker.</summary>
    private ImportViewModel Importing()
    {
        var services = AppServices.Start(
            Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
        return new ImportViewModel(
            services, new NoFiles(), new SettingsStore(services.SettingsPath),
            (_, _) => { }, () => Task.CompletedTask);
    }

    private static Task InWindow(
        Func<MainWindow, MainWindowViewModel, Task> body, string folder, IUpdates? updates = null)
    {
        // Dispatch has three overloads: Action, Func<TResult>, and Func<Task<TResult>>. An
        // async lambda with no return value has natural type Func<Task>, which binds to the
        // Func<TResult> overload with TResult inferred as Task itself - that overload wraps
        // the call in Task.FromResult(...), which is always already complete, so the inner
        // task (the one actually running the window and body) is handed back as an inert
        // result that nobody awaits: every exception and failed assertion inside was lost,
        // and every test using this helper passed unconditionally. Giving the lambda a return
        // value makes its natural type Func<Task<int>>, which binds to the Func<Task<TResult>>
        // overload instead - that one forwards the real task, so Dispatch actually waits for
        // it and actually observes its exception.
        Func<Task<int>> action = async () =>
        {
            Directory.CreateDirectory(folder);
            var services = AppServices.Start(
                Path.Combine(folder, "contacts.db"),
                Path.Combine(folder, "settings.json"));
            var window = new MainWindow(services, updates);
            window.Show();
            await window.FirstScreen;

            var model = (MainWindowViewModel)window.DataContext!;
            await body(window, model);
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(action, CancellationToken.None);
    }

    [Fact]
    public Task An_empty_list_opens_on_the_people_screen() => InWindow((window, model) =>
    {
        // Which is where the Import button is, and so where somebody with nothing yet
        // has to start.
        Assert.IsType<PeopleViewModel>(model.Current);
        Assert.StartsWith("Yours Truly", window.Title, StringComparison.Ordinal);
        return Task.CompletedTask;
    }, _folder);

    [Fact]
    public async Task With_people_in_the_directory_the_window_opens_on_send()
    {
        await SeedThreeAsync();
        await InWindow((window, model) =>
        {
            Assert.IsType<SendViewModel>(model.Current);
            Assert.Equal(3, ((SendViewModel)model.Current).Rows.Count);
            Assert.True(window.FindControl<RadioButton>("NavSend")!.IsChecked);
            Assert.False(window.FindControl<RadioButton>("NavPeople")!.IsChecked);
            return Task.CompletedTask;
        }, _folder);
    }

    [Fact]
    public Task The_title_bar_names_the_running_version() => InWindow((window, _) =>
    {
        // Under `dotnet test` the entry assembly is the test host, so the number is
        // whatever that happens to be. The shape is the thing worth pinning: three
        // parts, matching how the releases are named, not the four-part assembly form.
        Assert.Matches(@"^Yours Truly \(v\d+\.\d+\.\d+\)$", window.Title);
        return Task.CompletedTask;
    }, _folder);

    [Fact]
    public Task A_file_it_could_not_read_says_so_instead_of_offering_an_import() =>
        InWindow(async (window, model) =>
        {
            var import = Importing();
            model.Current = import;

            var refs = Path.Combine(_folder, "refs.pdf");
            File.WriteAllBytes(refs, SyntheticRoster.Nameless());
            await import.LoadAsync(refs);

            // Five people it can reach and none it can name. The old reader would have
            // shown a green button over an import of nobody at all.
            Assert.False(import.IsReady);
            Assert.True(import.ReadLooksWrong);
            Assert.Contains("5 of 5", import.NamelessNote, StringComparison.Ordinal);

            // And on screen, not merely on the view model — this warning is the whole
            // safeguard, so a collapsed ancestor would undo it.
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            var shown = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(OnScreen).Select(t => t.Text ?? "").ToList();
            Assert.Contains(shown, t => t.Contains("5 of 5", StringComparison.Ordinal));
        }, _folder);

    [Fact]
    public Task The_import_screen_shows_what_it_made_of_each_column() =>
        InWindow(async (window, model) =>
        {
            var import = Importing();
            model.Current = import;

            var roster = Path.Combine(_folder, "roster.pdf");
            File.WriteAllBytes(roster, SyntheticRoster.Table());
            await import.LoadAsync(roster);

            Assert.True(import.HasFile);
            Assert.True(import.IsReady);
            Assert.Equal(["Player", "Parent Email", "Cell", "Team"],
                import.Columns.Select(c => c.Heading));
            Assert.Equal(3, import.Added);

            // Render it. A column that binds but never appears is the failure worth
            // catching, and this screen is nothing but columns.
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            var headings = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(OnScreen).Select(t => t.Text).ToList();
            Assert.Contains("Parent Email", headings);
            Assert.Contains("a.ashgrove@example.com", string.Join(" ", headings), StringComparison.Ordinal);
        }, _folder);

    [Fact]
    public Task A_file_that_maps_cleanly_can_be_imported_straight_away() =>
        InWindow(async (_, model) =>
        {
            // No list open, one list remembered — what a fresh install looks like the
            // first time somebody imports into a list they made earlier.
            var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
            var saved = Path.Combine(_folder, "alder-singles.db");
            AppServices.Start(saved, store.Path);
            store.Save(store.Load() with
            {
                DatabasePath = "",
                Lists = [new YoursTruly.Messaging.Settings.SavedList("Alder singles", saved)],
            });

            var services = AppServices.Start(settingsPath: store.Path);
            Assert.False(services.HasList);

            var import = new ImportViewModel(
                services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
            model.Current = import;

            var file = Path.Combine(_folder, "singles.pdf");
            File.WriteAllBytes(file, SyntheticReport.Build());
            await import.LoadAsync(file);

            // Seven columns, every one of them understood, and a list to put them in.
            Assert.Equal(7, import.Columns.Count);
            Assert.Equal("", import.MappingProblem);
            Assert.True(import.HasFile);
            Assert.True(import.HasTarget);
            Assert.True(import.IsReady, "the import button is disabled with nothing wrong to show");
        }, _folder);

    [Fact]
    public Task Choosing_where_to_save_enables_the_import_button() =>
        InWindow(async (_, model) =>
        {
            // A fresh install: no list open and none remembered, so the import screen
            // opens with nowhere to put anybody and the button correctly disabled. Its
            // own settings file, because the window this runs in has already made one
            // and put a list in it.
            var store = new SettingsStore(Path.Combine(_folder, "fresh", "settings.json"));
            var services = AppServices.Start(settingsPath: store.Path);
            var import = new ImportViewModel(
                services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
            model.Current = import;

            var file = Path.Combine(_folder, "singles.pdf");
            File.WriteAllBytes(file, SyntheticReport.Build());
            await import.LoadAsync(file);

            Assert.True(import.HasFile);
            Assert.Equal("", import.MappingProblem);
            Assert.False(import.HasTarget);
            Assert.False(import.IsReady);

            // Pointing at a list is the last thing missing, and the button has to
            // notice. It did not: HasTarget was announced and IsReady was not, so the
            // path appeared on screen beside a button that stayed grey for no visible
            // reason.
            var told = new List<string>();
            import.PropertyChanged += (_, e) => told.Add(e.PropertyName ?? "");

            import.Target = new ListChoice("Alder singles", Path.Combine(_folder, "alder.db"));

            Assert.Contains(nameof(ImportViewModel.IsReady), told);
            Assert.True(import.IsReady);
        }, _folder);

    [Fact]
    public Task Changing_what_a_column_is_changes_what_the_import_would_do() =>
        InWindow(async (_, model) =>
        {
            var import = Importing();
            model.Current = import;

            var roster = Path.Combine(_folder, "roster.pdf");
            File.WriteAllBytes(roster, SyntheticRoster.Table());
            await import.LoadAsync(roster);

            Assert.Contains("U12 Blue", import.GroupLine, StringComparison.Ordinal);

            // Say the team column is not worth keeping, and the groups go with it.
            import.Columns.Single(c => c.Heading == "Team").Choice = FieldChoice.Of(ImportField.Ignore);
            Assert.Equal("", import.GroupLine);

            // Say the names are not names, and the screen says why it cannot go on.
            import.Columns.Single(c => c.Heading == "Player").Choice = FieldChoice.Of(ImportField.Ignore);
            Assert.False(import.IsReady);
            Assert.Contains("names", import.MappingProblem, StringComparison.OrdinalIgnoreCase);
        }, _folder);

    [Fact]
    public Task An_update_found_at_startup_is_fetched_and_offers_a_restart()
    {
        var github = new FakeUpdates { Offers = "1.0.9" };
        return InWindow(async (window, model) =>
        {
            await model.CheckForUpdateAsync();

            Assert.Equal(1, github.Checks);
            Assert.Equal(1, github.Downloads);
            Assert.True(model.UpdateReady);

            // It has to actually reach the rail, not just the view model.
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // The rail's one update button changes job rather than appearing.
            var button = Assert.Single(
                window.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == "Restart & install v1.0.9");
            Assert.True(OnScreen(button), "the restart button is in the tree but not on screen");
        }, _folder, github);
    }

    [Fact]
    public Task The_restart_button_says_which_version_is_waiting()
    {
        var github = new FakeUpdates { Offers = "1.0.9" };
        return InWindow(async (window, model) =>
        {
            await model.CheckForUpdateAsync();

            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // Knowing what you are about to install is worth a line of chrome.
            Assert.Contains(
                window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text == "Version 1.0.9 is downloaded and waiting" && OnScreen(t));
        }, _folder, github);
    }

    [Fact]
    public Task Nothing_newer_leaves_the_rail_alone()
    {
        var github = new FakeUpdates { Offers = null };
        return InWindow(async (window, model) =>
        {
            await model.CheckForUpdateAsync();

            Assert.Equal(1, github.Checks);
            Assert.Equal(0, github.Downloads);
            Assert.False(model.UpdateReady);

            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // The button stays, offering to look again; it just does not offer to
            // restart into something that is not there.
            Assert.DoesNotContain(
                window.GetVisualDescendants().OfType<Button>(),
                b => (b.Content as string)?.StartsWith("Restart", StringComparison.Ordinal) == true
                  && OnScreen(b));
            Assert.Contains(
                window.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == "Check for updates" && OnScreen(b));
        }, _folder, github);
    }

    [Fact]
    public Task The_rail_offers_to_look_for_an_update_and_says_what_it_found()
    {
        var github = new FakeUpdates { Offers = null };
        return InWindow(async (_, model) =>
        {
            Assert.Equal("Check for updates", model.UpdateButton);

            await model.UpdateCommand.ExecuteAsync(null);

            // Somebody asked, so every outcome is reported — unlike the quiet check at
            // start-up, which says nothing when there is nothing.
            Assert.Equal(1, github.Checks);
            Assert.Equal("You have the newest version.", model.UpdateCaption);
            Assert.False(model.UpdateReady);
        }, _folder, github);
    }

    [Fact]
    public Task A_build_folder_is_told_so_rather_than_left_looking_broken()
    {
        var github = new FakeUpdates { Installed = false, Offers = "1.0.9" };
        return InWindow(async (_, model) =>
        {
            await model.UpdateCommand.ExecuteAsync(null);

            Assert.Equal(0, github.Checks);
            Assert.Contains("build folder", model.UpdateCaption, StringComparison.Ordinal);
        }, _folder, github);
    }

    [Fact]
    public Task Changes_since_import_is_only_on_the_rail_when_there_are_some()
    {
        return InWindow(async (window, model) =>
        {
            var id = await SeedOneAsync(AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")));

            await model.ShowPeopleAsync();
            Assert.False(model.HasChanges);

            var entry = window.FindControl<RadioButton>("NavChanges")!;
            Assert.False(OnScreen(entry));

            // Correcting somebody gives that screen something to show.
            await using (var db = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")).Db())
            {
                await new YoursTruly.Data.DirectoryService(db).UpdateDetailsAsync(
                    id, "corrected@example.com", null, null, AppServices.Today);
            }

            await model.ShowPeopleAsync();
            Assert.True(model.HasChanges);

            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));
            Assert.True(OnScreen(entry));
        }, _folder);
    }

    [Fact]
    public Task A_copy_run_from_a_build_folder_never_looks_for_an_update()
    {
        // Velopack can only replace an installed copy, so asking GitHub would spend a
        // round trip to be told something it already knows.
        var github = new FakeUpdates { Installed = false, Offers = "1.0.9" };
        return InWindow(async (_, model) =>
        {
            await model.CheckForUpdateAsync();

            Assert.Equal(0, github.Checks);
            Assert.False(model.UpdateReady);
        }, _folder, github);
    }

    [Fact]
    public Task An_update_check_that_fails_says_nothing_at_all()
    {
        // Nobody asked for this check, so an error about GitHub at start-up would be
        // noise about something the user was not doing.
        var github = new FakeUpdates { Offers = "1.0.9", Fails = new HttpRequestException("no network") };
        return InWindow(async (window, model) =>
        {
            await model.CheckForUpdateAsync();

            Assert.False(model.UpdateReady);

            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // The button stays, offering to look again; it just does not offer to
            // restart into something that is not there.
            Assert.DoesNotContain(
                window.GetVisualDescendants().OfType<Button>(),
                b => (b.Content as string)?.StartsWith("Restart", StringComparison.Ordinal) == true
                  && OnScreen(b));
            Assert.Contains(
                window.GetVisualDescendants().OfType<Button>(),
                b => b.Content as string == "Check for updates" && OnScreen(b));
        }, _folder, github);
    }

    [Fact]
    public Task Restarting_from_the_rail_applies_the_update()
    {
        var github = new FakeUpdates { Offers = "1.0.9" };
        return InWindow(async (_, model) =>
        {
            await model.CheckForUpdateAsync();
            model.RestartToUpdateCommand.Execute(null);
            Assert.Equal(1, github.Restarts);
        }, _folder, github);
    }

    [Fact]
    public Task Every_screen_opens() => InWindow(async (_, model) =>
    {
        await model.ShowPeopleAsync();
        Assert.IsType<PeopleViewModel>(model.Current);

        await model.ShowSendAsync();
        Assert.IsType<SendViewModel>(model.Current);

        await model.ShowChangesAsync();
        Assert.IsType<ChangesViewModel>(model.Current);

        await model.ShowHistoryAsync();
        Assert.IsType<HistoryViewModel>(model.Current);

        model.ShowSetup();
        Assert.IsType<SetupViewModel>(model.Current);

        await model.ShowGroupsAsync();
        Assert.IsType<GroupsViewModel>(model.Current);
    }, _folder);

    /// <summary>Alt and the underlined letter moves along the rail, for anybody who
    /// would rather not reach for the mouse.</summary>
    [Fact]
    public Task The_rail_can_be_reached_from_the_keyboard() => InWindow(async (window, model) =>
    {
        await model.ShowPeopleAsync();
        window.Focus();

        window.KeyPressQwerty(Avalonia.Input.PhysicalKey.M, Avalonia.Input.RawInputModifiers.Alt);
        window.KeyReleaseQwerty(Avalonia.Input.PhysicalKey.M, Avalonia.Input.RawInputModifiers.Alt);
        for (var i = 0; i < 20 && model.Current is not HistoryViewModel; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Yield();
        }

        Assert.IsType<HistoryViewModel>(model.Current);
        Assert.True(window.FindControl<RadioButton>("NavHistory")!.IsChecked);
    }, _folder);

    [Fact]
    public Task Importing_is_a_button_on_people_rather_than_a_place_on_the_rail() =>
        InWindow(async (window, model) =>
        {
            Assert.Null(window.FindControl<RadioButton>("NavImport"));

            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;
            Assert.True(people.CanImport);

            // The button opens the file picker; this one picks nothing, so the user
            // is handed straight back rather than left on an empty screen.
            await people.ImportCommand.ExecuteAsync(null);
            Assert.IsType<PeopleViewModel>(model.Current);
        }, _folder);

    [Fact]
    public Task A_new_database_shows_an_empty_directory_rather_than_failing() =>
        InWindow(async (_, model) =>
        {
            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;
            Assert.Empty(people.Rows);
            Assert.Equal("0 people", people.Summary);
        }, _folder);

    [Fact]
    public Task The_send_screen_offers_nobody_when_the_directory_is_empty() =>
        InWindow(async (_, model) =>
        {
            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            Assert.Empty(send.Rows);
            Assert.Equal("Send to 0 people", send.SendLabel);
        }, _folder);

    [Fact]
    public Task Setup_starts_from_the_settings_on_disk_and_says_where_the_file_is() =>
        InWindow((_, model) =>
        {
            model.ShowSetup();
            var setup = (SetupViewModel)model.Current;

            Assert.Equal("smtp.gmail.com", new SettingsStore(setup.SettingsPath).Load().Email.Host);
            Assert.EndsWith("contacts.db", setup.DatabasePath, StringComparison.Ordinal);
            return Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task The_rail_names_the_person_not_the_stake() => InWindow((_, model) =>
    {
        // Nothing filled in yet, so it asks rather than inventing an organisation.
        Assert.Equal("SET UP WHO THIS IS FROM", model.SenderLabel);
        return Task.CompletedTask;
    }, _folder);

    [Fact]
    public Task A_message_is_signed_with_whatever_setup_says() =>
        InWindow(async (_, model) =>
        {
            var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
            store.Save(store.Load() with { Signature = "Jonathan Allen, Thunder FC" });

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            send.Body = "Practice is Friday at 6:30.";

            Assert.Equal("Practice is Friday at 6:30.\n\u2014 Jonathan Allen, Thunder FC",
                send.MessagePreview);
            Assert.Contains("one text message", send.LengthLine, StringComparison.Ordinal);

            // The rail has room for a name, not a whole signature, so it takes the
            // first line up to the comma.
            await model.ShowPeopleAsync();
            Assert.Equal("JONATHAN ALLEN", model.SenderLabel);
        }, _folder);

    [Fact]
    public Task The_send_screen_shows_how_much_of_gmails_daily_limit_is_left() =>
        InWindow(async (window, model) =>
        {
            var services = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            await SeedOneAsync(services);

            var store = new SettingsStore(services.SettingsPath);
            store.Save(store.Load() with
            {
                Email = new EmailSettings { Address = "me@gmail.com", AppPassword = "xxxx xxxx xxxx xxxx" },
            });

            // 480 already gone out in the last hour, against a free account's 500.
            await using (var db = services.Db())
            {
                var person = await db.People.FirstAsync();
                var batch = new YoursTruly.Data.Entities.MessageBatch
                {
                    Body = "earlier", AudienceDescription = "Everyone (480)",
                };
                for (var i = 0; i < 480; i++)
                    batch.Deliveries.Add(new YoursTruly.Data.Entities.MessageDelivery
                    {
                        PersonId = person.Id,
                        Channel = Channel.Email,
                        Address = "a.ashgrove@example.com",
                        Status = YoursTruly.Data.Entities.DeliveryStatus.Sent,
                        SentAt = DateTimeOffset.UtcNow.AddHours(-1),
                    });
                db.MessageBatches.Add(batch);
                await db.SaveChangesAsync();
            }

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;

            Assert.True(send.QuotaShown);
            Assert.Equal("480 of 500", send.QuotaCount);
            // Loud, because 480 of 500 is close enough that the next send may not fit.
            // The over-the-limit wording is covered in GmailQuotaTests, which does not
            // need 500 seeded deliveries to get there.
            Assert.True(send.QuotaLoud);
            Assert.Contains("most of what Gmail allows", send.QuotaAdvice, StringComparison.Ordinal);
            Assert.InRange(send.QuotaFill, 0.96, 1.0);

            // On screen, not merely on the view model — a warning inside a collapsed
            // ancestor protects nobody.
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            var shown = window.GetVisualDescendants().OfType<TextBlock>()
                .Where(OnScreen).Select(t => t.Text ?? "").ToList();
            Assert.Contains(shown, t => t.Contains("480 of 500", StringComparison.Ordinal));
        }, _folder);

    [Fact]
    public Task A_send_from_a_provider_with_no_known_limit_says_nothing_about_quotas() =>
        InWindow(async (_, model) =>
        {
            var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
            store.Save(store.Load() with
            {
                Email = new EmailSettings
                {
                    Address = "me@fastmail.com", AppPassword = "x", Host = "smtp.fastmail.com",
                },
            });

            await model.ShowSendAsync();
            Assert.False(((SendViewModel)model.Current).QuotaShown);
        }, _folder);

    [Theory]
    [InlineData(TextTransport.Twilio, false)]
    [InlineData(TextTransport.AndroidGateway, true)]
    [InlineData(TextTransport.BlueBubbles, true)]
    [InlineData(TextTransport.MacRelay, true)]
    public Task The_wait_between_texts_is_only_mentioned_when_there_is_one(
        TextTransport via, bool paced) =>
        InWindow(async (_, model) =>
        {
            var services = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            await SeedOneAsync(services);
            await SeedTextableAsync(services, "Quilley", "+14355550122");
            await SeedTextableAsync(services, "Winslade", "+14355550133");

            var store = new SettingsStore(services.SettingsPath);
            store.Save(store.Load() with { TextVia = via });

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            send.SendVia = SendVia.Text;

            Assert.True(send.TextCount > 1, "the fixture needs more than one text for a gap to exist");
            Assert.Equal(paced, send.PaceLine.Length > 0);
        }, _folder);

    /// <summary>Somebody who can be texted, for the pacing tests.</summary>
    private static async Task SeedTextableAsync(AppServices services, string last, string phone)
    {
        await using var db = services.Db();
        var person = new YoursTruly.Data.Entities.Person
        {
            LastName = last, FirstName = "Someone", DisplayName = $"{last}, Someone",
            ImportedPhone = phone,
            FirstSeenOn = new DateOnly(2026, 9, 16), LastSeenOn = new DateOnly(2026, 9, 16),
            PreferredChannels = ChannelSet.Of(Channel.Text),
        };
        person.ContactPoints.Add(new YoursTruly.Data.Entities.ContactPoint
        {
            PersonId = person.Id,
            Kind = YoursTruly.Data.Entities.ContactKind.Phone,
            Value = phone,
            Normalized = phone,
        });
        db.People.Add(person);
        await db.SaveChangesAsync();
    }

    /// <summary>Seeds one person so the list screens have something to show.</summary>
    private static async Task<Guid> SeedOneAsync(AppServices services)
    {
        await using var db = services.Db();
        var person = new YoursTruly.Data.Entities.Person
        {
            LastName = "Ashgrove", FirstName = "Adelaide", DisplayName = "Ashgrove, Adelaide",
            Age = 40, BirthMonth = 3, BirthDay = 4,
            ImportedEmail = "a.ashgrove@example.com", ImportedPhone = "(435) 555-0111",
            FirstSeenOn = new DateOnly(2026, 9, 16), LastSeenOn = new DateOnly(2026, 9, 16),
        };

        // The contact points too, as an import always writes them. Without the phone
        // one, nothing can be sent to this person by text and half these tests are
        // asserting about somebody who cannot be reached.
        person.ContactPoints.Add(new YoursTruly.Data.Entities.ContactPoint
        {
            PersonId = person.Id,
            Kind = YoursTruly.Data.Entities.ContactKind.Phone,
            Source = YoursTruly.Data.Entities.ContactSource.Imported,
            Value = "(435) 555-0111", Normalized = "+14355550111", IsPreferred = true,
            AddedOn = new DateOnly(2026, 9, 16), LastSeenInImportOn = new DateOnly(2026, 9, 16),
        });
        person.ContactPoints.Add(new YoursTruly.Data.Entities.ContactPoint
        {
            PersonId = person.Id,
            Kind = YoursTruly.Data.Entities.ContactKind.Email,
            Source = YoursTruly.Data.Entities.ContactSource.Imported,
            Value = "a.ashgrove@example.com", Normalized = "a.ashgrove@example.com", IsPreferred = true,
            AddedOn = new DateOnly(2026, 9, 16), LastSeenInImportOn = new DateOnly(2026, 9, 16),
        });

        db.People.Add(person);
        await db.SaveChangesAsync();
        return person.Id;
    }

    private static ScrollViewer Scroller(Window window, string name) =>
        window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == name);

    private static void Resize(Window window, double width, double height)
    {
        window.Width = width;
        window.Height = height;
        // Headless has no compositor driving frames, so the layout pass has to be
        // asked for: measure and arrange against the new size, then let bindings settle.
        window.Measure(new Size(width, height));
        window.Arrange(new Rect(0, 0, width, height));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The lists are the point of these screens, so they take whatever room
    /// the window has rather than a height picked in advance. Asserted by measuring,
    /// because a fixed height looks perfectly fine until somebody maximises.</summary>
    [Theory]
    [InlineData("people", "PeopleScroller")]
    [InlineData("send", "RecipientScroller")]
    public Task A_list_grows_with_the_window(string screen, string scroller) =>
        InWindow(async (window, model) =>
        {
            switch (screen)
            {
                case "people": await model.ShowPeopleAsync(); break;
                default: await model.ShowSendAsync(); break;
            }

            Resize(window, 1000, 700);
            var small = Scroller(window, scroller).Bounds;

            Resize(window, 1500, 1050);
            var large = Scroller(window, scroller).Bounds;

            Assert.True(large.Height > small.Height + 250,
                $"{scroller} was {small.Height:0} tall in a 700px window and {large.Height:0} in a 1050px one");
            // Most of the extra 500px, not all of it: on Send the message column takes a
            // share too, up to its 400px cap, so it has room at the smallest window.
            Assert.True(large.Width > small.Width + 300,
                $"{scroller} was {small.Width:0} wide in a 1000px window and {large.Width:0} in a 1500px one");
        }, _folder);

    /// <summary>At the smallest window the filters wrap onto several lines; the list of
    /// people must still get room of its own rather than being pushed off the bottom.</summary>
    [Fact]
    public Task The_smallest_window_still_shows_people_to_send_to() =>
        InWindow(async (window, model) =>
        {
            await model.ShowSendAsync();
            Resize(window, 900, 540);

            var list = Scroller(window, "RecipientScroller");
            Assert.True(list.Bounds.Height >= 150,
                $"the recipient list was squeezed to {list.Bounds.Height:0}px");
            Assert.True(list.Bounds.Width >= 300,
                $"the recipient list was {list.Bounds.Width:0}px wide, too narrow for a name and its chips");
        }, _folder);

    /// <summary>Who it goes to sits beside what to say, so writing a message never
    /// means scrolling past the list of people first — however many of them there are.</summary>
    [Fact]
    public Task The_message_form_is_reachable_without_scrolling_past_the_recipients() =>
        InWindow(async (window, model) =>
        {
            await model.ShowSendAsync();
            Resize(window, 1100, 620);

            var list = Scroller(window, "RecipientScroller");
            var compose = Scroller(window, "ComposeScroller");

            Assert.True(list.Bounds.Height >= 170,
                $"the recipient list was squeezed to {list.Bounds.Height:0}px");

            // Side by side, not stacked: the form starts no lower than the list does.
            var listTop = list.TranslatePoint(default, window)!.Value.Y;
            var composeTop = compose.TranslatePoint(default, window)!.Value.Y;
            Assert.True(composeTop <= listTop + 1,
                $"the form begins {composeTop - listTop:0}px below the list, so it is still stacked underneath it");

            Assert.True(compose.Bounds.Width > 300, "the form has no room to be written in");
        }, _folder);

    [Fact]
    public Task A_tall_window_gives_the_extra_room_to_the_list_rather_than_scrolling() =>
        InWindow(async (window, model) =>
        {
            await model.ShowSendAsync();

            Resize(window, 1440, 960);
            var roomy = Scroller(window, "RecipientScroller").Bounds.Height;

            Resize(window, 1100, 620);
            var cramped = Scroller(window, "RecipientScroller").Bounds.Height;

            Assert.True(roomy > cramped + 150,
                $"the list was {cramped:0}px in a short window and only {roomy:0}px in a tall one");
        }, _folder);

    [Fact]
    public Task Setup_scrolls_on_its_own_now_that_the_window_does_not() =>
        InWindow((window, model) =>
        {
            model.ShowSetup();
            Resize(window, 1000, 700);

            // Setup is a long form; with the window's scroller gone it must bring its own
            // or the last card becomes unreachable.
            var scrollers = window.GetVisualDescendants().OfType<ScrollViewer>().ToList();
            Assert.NotEmpty(scrollers);
            Assert.Contains(scrollers, s => s.Extent.Height > s.Viewport.Height);
            return Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task A_person_can_be_corrected_and_the_correction_reaches_the_lcr_list() =>
        InWindow(async (_, model) =>
        {
            await SeedOneAsync(AppServices.Start(Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")));

            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;
            var row = Assert.Single(people.Rows);

            Assert.Null(people.Editing);
            row.EditCommand.Execute(null);
            var editor = Assert.IsType<PersonEditor>(people.Editing);
            Assert.Equal("Ashgrove, Adelaide", editor.Name);
            Assert.Equal("a.ashgrove@example.com", editor.Email);

            editor.Email = "adelaide.new@example.com";
            await editor.SaveCommand.ExecuteAsync(null);

            Assert.Null(people.Editing);
            Assert.Contains("Changes since import", people.EditStatus, StringComparison.Ordinal);
            Assert.Equal("adelaide.new@example.com", Assert.Single(people.Rows).Person.Email);

            // And the correction is what that screen lists, because the file this
            // person was imported from still has the old address.
            await model.ShowChangesAsync();
            var changes = (ChangesViewModel)model.Current;
            var correction = Assert.Single(changes.Rows);
            Assert.Equal("Ashgrove, Adelaide", correction.PersonName);
            Assert.Equal("adelaide.new@example.com", correction.Value);
            Assert.Equal("Email", correction.KindLabel);

            // Ticking it off takes it off the list and leaves the detail in place.
            await correction.DoneCommand.ExecuteAsync(null);
            Assert.Empty(changes.Rows);
            Assert.True(changes.IsEmpty);

            await model.ShowPeopleAsync();
            Assert.Equal("adelaide.new@example.com",
                Assert.Single(((PeopleViewModel)model.Current).Rows).Person.Email);
        }, _folder);

    [Fact]
    public Task A_list_that_came_straight_out_of_a_file_has_nothing_to_put_back() =>
        InWindow(async (_, model) =>
        {
            await SeedOneAsync(AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")));

            await model.ShowChangesAsync();
            var changes = (ChangesViewModel)model.Current;

            Assert.Empty(changes.Rows);
            Assert.True(changes.IsEmpty);
            Assert.Contains("Nothing has changed", changes.Summary, StringComparison.Ordinal);
        }, _folder);

    [Fact]
    public Task Choosing_a_channel_for_everyone_overrides_what_each_person_picked() =>
        InWindow(async (_, model) =>
        {
            await SeedOneAsync(AppServices.Start(Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")));

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            var row = Assert.Single(send.Rows);

            // Nobody has chosen a channel, so nobody can be reached.
            Assert.Equal("Send to 0 people", send.SendLabel);
            Assert.True(send.AnyUnreachable);

            send.SendVia = SendVia.Text;
            Assert.Equal("Send to 1 person", send.SendLabel);
            Assert.Equal(1, send.TextCount);
            Assert.False(send.AnyUnreachable);

            // Every option does what it says — calling everyone once did nothing at all.
            send.SendVia = SendVia.Call;
            Assert.Equal(1, send.VoiceCount);
            Assert.Equal(0, send.TextCount);
            send.SendVia = SendVia.Email;
            Assert.Equal(1, send.EmailCount);

            // Or set it on the row, which sticks for next time.
            send.SendVia = SendVia.EachPersonsChoice;
            await row.ChooseEmailCommand.ExecuteAsync(null);
            Assert.True(row.Channels.Has(Channel.Email));
            Assert.Equal(1, send.EmailCount);
            Assert.Equal("Send to 1 person", send.SendLabel);
        }, _folder);

    private async Task SeedThreeAsync()
    {
        await using var db = AppServices.Start(
            Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")).Db();
        var directory = new DirectoryService(db);
        foreach (var (last, first) in new[] { ("Ashgrove", "Adelaide"), ("Bellweather", "Horatio"), ("Carrowmore", "Ophelia") })
            await directory.AddPersonAsync(last, first, $"{first.ToLowerInvariant()}@example.com",
                null, null, AppServices.Today);
    }

    [Fact]
    public Task The_people_ticked_on_the_send_screen_can_be_saved_as_a_group_and_sent_to_again() =>
        InWindow(async (_, model) =>
        {
            await SeedThreeAsync();
            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            Assert.Equal(3, send.Rows.Count);

            send.SelectNoneCommand.Execute(null);
            send.Rows[0].IsSelected = true;
            send.Rows[2].IsSelected = true;

            send.StartSavingGroupCommand.Execute(null);
            Assert.True(send.SavingGroup);
            send.NewGroupName = "  Choir ";
            await send.SaveGroupCommand.ExecuteAsync(null);

            Assert.False(send.SavingGroup);
            Assert.Contains("Saved 2 people as “Choir”", send.GroupStatus, StringComparison.Ordinal);

            // Next time: choose the group instead of ticking people again.
            send.SelectAllCommand.Execute(null);
            Assert.Single(send.GroupPicks, o => o.Name == "Choir").IsTicked = true;
            Assert.Equal("Choir", send.GroupLabel);
            Assert.Equal(["Ashgrove, Adelaide", "Carrowmore, Ophelia"], send.Rows.Select(r => r.Name));

            // Saving under the same name again adds to it rather than making a second one.
            send.AnyGroupCommand.Execute(null);
            Assert.Equal("Any group", send.GroupLabel);
            send.SelectNoneCommand.Execute(null);
            send.Rows[1].IsSelected = true;
            send.StartSavingGroupCommand.Execute(null);
            send.NewGroupName = "choir";
            await send.SaveGroupCommand.ExecuteAsync(null);
            Assert.Contains("now has 3 people", send.GroupStatus, StringComparison.Ordinal);
            Assert.Single(send.GroupPicks);
        }, _folder);

    [Fact]
    public Task Several_groups_can_be_ticked_and_the_list_is_everyone_in_any_of_them() =>
        InWindow(async (_, model) =>
        {
            await SeedThreeAsync();
            await using (var db = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")).Db())
            {
                var everyone = await new DirectoryService(db).RecipientsAsync();
                Guid Id(string last) => everyone.Single(p => p.LastName == last).Id;
                var groups = new GroupService(db);
                await groups.SaveMembersAsync("Choir", [Id("Ashgrove"), Id("Bellweather")]);
                await groups.SaveMembersAsync("Youth", [Id("Bellweather")]);
            }

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            Assert.Equal("Any group", send.GroupLabel);
            var choir = Assert.Single(send.GroupPicks, g => g.Name == "Choir");
            var youth = Assert.Single(send.GroupPicks, g => g.Name == "Youth");

            youth.IsTicked = true;
            Assert.Equal(["Bellweather, Horatio"], send.Rows.Select(r => r.Name));

            // Horatio is in both and is still one row, one message.
            choir.IsTicked = true;
            Assert.Equal("Choir, Youth", send.GroupLabel);
            Assert.Equal(["Ashgrove, Adelaide", "Bellweather, Horatio"], send.Rows.Select(r => r.Name));
            Assert.Equal("2 selected", send.SelectedLine);

            // With two ticked, neither name is the obvious one to save under.
            send.StartSavingGroupCommand.Execute(null);
            Assert.Equal("", send.NewGroupName);
            send.CancelSavingGroupCommand.Execute(null);

            youth.IsTicked = false;
            send.StartSavingGroupCommand.Execute(null);
            Assert.Equal("Choir", send.NewGroupName);
            send.CancelSavingGroupCommand.Execute(null);

            send.ClearFiltersCommand.Execute(null);
            Assert.All(send.GroupPicks, g => Assert.False(g.IsTicked));
            Assert.Equal("Any group", send.GroupLabel);
            Assert.Equal(3, send.Rows.Count);
        }, _folder);

    [Fact]
    public Task Someone_s_groups_can_be_set_from_their_editor_on_the_people_screen() =>
        InWindow(async (_, model) =>
        {
            await SeedThreeAsync();
            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;

            people.Rows[0].EditCommand.Execute(null);
            var editor = Assert.IsType<PersonEditor>(people.Editing);
            Assert.False(editor.HasGroups);
            Assert.False(people.Rows[0].HasGroups);
            editor.NewGroup = "Ward reps";
            await editor.SaveCommand.ExecuteAsync(null);

            // The list says so straight away, under their name, without reopening it.
            Assert.Equal("Ward reps", people.Rows[0].GroupLine);
            Assert.True(people.Rows[0].HasGroups);
            Assert.False(people.Rows[1].HasGroups);

            people.Group = Assert.Single(people.GroupOptions, o => o.Name == "Ward reps");
            Assert.Equal("Ashgrove, Adelaide", Assert.Single(people.Rows).Name);

            // Unticking them takes them out again.
            Assert.Single(people.Rows).EditCommand.Execute(null);
            editor = Assert.IsType<PersonEditor>(people.Editing);
            editor.Groups[0].IsMember = false;
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Empty(people.Rows);
        }, _folder);

    [Fact]
    public Task A_group_is_made_filled_renamed_and_deleted_on_the_groups_screen() =>
        InWindow(async (window, model) =>
        {
            await SeedThreeAsync();
            await model.ShowGroupsAsync();
            var groups = (GroupsViewModel)model.Current;
            Assert.True(groups.NoGroups);
            Assert.True(window.FindControl<RadioButton>("NavGroups")!.IsChecked);

            await groups.CreateGroupCommand.ExecuteAsync(null);
            Assert.Contains("name first", groups.Status, StringComparison.Ordinal);

            groups.NewGroupName = "Choir";
            await groups.CreateGroupCommand.ExecuteAsync(null);
            Assert.Equal("Choir", groups.Selected?.Name);
            Assert.Empty(groups.Members);
            Assert.Equal(3, groups.Candidates.Count);

            // Search narrows who can be added; Add puts one in.
            groups.AddSearch = "horatio";
            await Assert.Single(groups.Candidates).ActCommand.ExecuteAsync(null);
            Assert.Equal("Bellweather, Horatio", Assert.Single(groups.Members).Name);
            Assert.Equal(2, groups.Candidates.Count);

            await groups.AddAllShownCommand.ExecuteAsync(null);
            Assert.Equal(3, groups.Members.Count);
            Assert.Empty(groups.Candidates);
            Assert.Equal("3 people", Assert.Single(groups.Groups).Count);

            await groups.Members[0].ActCommand.ExecuteAsync(null);
            Assert.Equal(2, groups.Members.Count);
            Assert.Contains("still on your list", groups.Status, StringComparison.Ordinal);

            // A second group with the same name is refused by pointing at the first.
            groups.NewGroupName = "choir";
            await groups.CreateGroupCommand.ExecuteAsync(null);
            Assert.Single(groups.Groups);
            Assert.Contains("already a group", groups.Status, StringComparison.Ordinal);

            groups.EditName = "Stake choir";
            await groups.RenameCommand.ExecuteAsync(null);
            Assert.Equal("Stake choir", groups.Selected?.Name);

            groups.StartDeletingCommand.Execute(null);
            Assert.True(groups.ConfirmingDelete);
            await groups.DeleteCommand.ExecuteAsync(null);
            Assert.True(groups.NoGroups);
            Assert.False(groups.HasSelection);
        }, _folder);

    [Fact]
    public Task Send_a_message_on_a_group_opens_send_with_just_that_group_ticked() =>
        InWindow(async (window, model) =>
        {
            await SeedThreeAsync();

            // Leave Send narrowed and partly unticked, as it might be from last time.
            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            send.Search = "nobody";
            send.SelectNoneCommand.Execute(null);

            await model.ShowGroupsAsync();
            var groups = (GroupsViewModel)model.Current;
            groups.NewGroupName = "Choir";
            await groups.CreateGroupCommand.ExecuteAsync(null);
            groups.AddSearch = "horatio";
            await groups.AddAllShownCommand.ExecuteAsync(null);
            groups.AddSearch = "ophelia";
            await groups.AddAllShownCommand.ExecuteAsync(null);
            Assert.Equal(2, groups.Members.Count);

            await groups.SendCommand.ExecuteAsync(null);

            Assert.Same(send, model.Current);
            Assert.True(window.FindControl<RadioButton>("NavSend")!.IsChecked);
            Assert.Equal("Choir", Assert.Single(send.GroupPicks, g => g.IsTicked).Name);
            Assert.Equal("Choir", send.GroupLabel);
            Assert.Equal("", send.Search);
            Assert.Equal(["Bellweather, Horatio", "Carrowmore, Ophelia"], send.Rows.Select(r => r.Name));
            Assert.All(send.Rows, r => Assert.True(r.IsSelected));
            Assert.Equal("2 selected", send.SelectedLine);
        }, _folder);

    [Fact]
    public Task Adding_somebody_shows_one_note_and_not_an_empty_box() =>
        InWindow(async (window, model) =>
        {
            await model.ShowPeopleAsync();
            ((PeopleViewModel)model.Current).AddPersonCommand.Execute(null);

            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // The note for correcting somebody does not apply while adding one. Its
            // visibility sat on the words rather than on the box, so the box still
            // painted its background and its padding: an empty purple bar above the
            // note that did apply.
            var wrongNote = Assert.Single(
                window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.StartsWith("Anything you change here", StringComparison.Ordinal) == true);
            Assert.False(OnScreen(wrongNote));

            var itsBox = wrongNote.GetVisualAncestors().OfType<Border>().First();
            Assert.False(OnScreen(itsBox), "the note's box is on screen with nothing in it");

            // And the one that does apply is there.
            Assert.Contains(
                window.GetVisualDescendants().OfType<TextBlock>(),
                t => t.Text?.StartsWith("Somebody you add by hand", StringComparison.Ordinal) == true
                  && OnScreen(t));
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task Somebody_no_file_carries_can_be_added_from_the_people_screen() =>
        InWindow(async (_, model) =>
        {
            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;
            Assert.Empty(people.Rows);

            people.AddPersonCommand.Execute(null);
            var editor = Assert.IsType<PersonEditor>(people.Editing);
            Assert.True(editor.IsNew);

            // A surname is the one thing required, since it is what the list sorts on.
            await editor.SaveCommand.ExecuteAsync(null);
            Assert.Contains("surname is needed", editor.Status, StringComparison.Ordinal);
            Assert.NotNull(people.Editing);

            editor.LastName = "Winslade";
            editor.FirstName = "Verity";
            editor.Phone = "(435) 555-0150";
            await editor.SaveCommand.ExecuteAsync(null);

            Assert.Null(people.Editing);
            Assert.Contains("no import will remove them", people.EditStatus, StringComparison.Ordinal);

            var row = Assert.Single(people.Rows);
            Assert.Equal("Winslade, Verity", row.Name);
            Assert.Equal("(435) 555-0150", row.Phone);
            Assert.Equal("+14355550150", row.Person.Phone);
        }, _folder);

    [Fact]
    public Task The_whole_import_page_can_be_scrolled_to() =>
        InWindow(async (window, model) =>
        {
            var import = Importing();
            model.Current = import;
            var file = Path.Combine(_folder, "singles.pdf");
            File.WriteAllBytes(file, SyntheticReport.Build());
            await import.LoadAsync(file);

            Resize(window, 1150, 900);

            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>()
                .Single(v => v.Name == "ImportScroller");
            scroller.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Resize(window, 1150, 900);

            // Scrolled to the bottom, the last thing on the page has to be above the
            // action bar rather than under it.
            var bar = window.GetVisualDescendants().OfType<Border>()
                .First(b => b.GetVisualDescendants().OfType<Button>()
                             .Any(x => Equals(x.Content, "Import these people")));
            var lastCard = window.GetVisualDescendants().OfType<ComboBox>()
                .Last(c => c.PlaceholderText == "Choose a list, or start one");

            var cardBottom = lastCard.TranslatePoint(new Point(0, lastCard.Bounds.Height), window)!.Value.Y;
            var barTop = bar.TranslatePoint(new Point(0, 0), window)!.Value.Y;

            Assert.True(cardBottom <= barTop + 1,
                $"the last control sits at {cardBottom:0} and the action bar starts at {barTop:0}, " +
                "so the end of the page cannot be reached");
        }, _folder);

    [Fact]
    public Task Setup_offers_a_way_into_the_twilio_account() =>
        InWindow(async (window, model) =>
        {
            model.ShowSetup();
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // A control that compiles but throws when it is realised would take the
            // whole screen down, so this is as much about it existing as where it goes.
            var link = Assert.Single(window.GetVisualDescendants().OfType<HyperlinkButton>(),
                l => l.NavigateUri?.Host == "console.twilio.com");
            Assert.Equal("Open the Twilio console", link.Content);
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task Setup_links_only_to_guides_that_exist() =>
        InWindow(async (window, model) =>
        {
            model.ShowSetup();
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            var guides = window.GetVisualDescendants().OfType<HyperlinkButton>()
                .Where(l => l.NavigateUri?.AbsolutePath.EndsWith(".md", StringComparison.Ordinal) == true)
                .Select(l => Path.GetFileName(l.NavigateUri!.AbsolutePath))
                .ToList();
            Assert.Contains("BLUEBUBBLES.md", guides);
            Assert.Contains("TEXTING-THROUGH-A-MAC.md", guides);

            // The links go to the copies on GitHub, so a guide renamed or moved here
            // would leave a button pointing at nothing.
            foreach (var guide in guides)
                Assert.True(File.Exists(Path.Combine(TestPaths.RepoRoot!, guide)), $"{guide} is not in the repository");
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task A_passed_test_stops_saying_so_once_the_details_change() =>
        InWindow(async (_, model) =>
        {
            model.ShowSetup();
            var setup = (SetupViewModel)model.Current;

            // Stand in for a test that passed, which is all the badge and the message
            // below it are: a statement about the details that were in the boxes.
            setup.EmailAddress = "someone@example.com";
            setup.EmailOk = true;
            setup.EmailStatus = "Sent a test message to someone@example.com.";

            setup.EmailAddress = "someone.else@example.com";

            Assert.False(setup.EmailOk);
            Assert.Equal("", setup.EmailStatus);

            setup.AccountSid = "AC-a-fake-sid";
            setup.TwilioOk = true;
            setup.TextStatus = "Sent you a test text.";
            setup.CallStatus = "Rang you.";

            setup.AuthToken = "something else";

            Assert.False(setup.TwilioOk);
            Assert.Equal("", setup.TextStatus);
            Assert.Equal("", setup.CallStatus);

            // And a phone route's test is about that route's details.
            setup.UseMacRelay = true;
            setup.TextStatus = "Your Mac sent a test message.";
            setup.MacRelayKey = "ABCDE-FGHJK-MNPQR-STUVW-XYZ23";
            Assert.Equal("", setup.TextStatus);
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task A_text_test_answers_right_under_its_own_button() =>
        InWindow(async (window, model) =>
        {
            model.ShowSetup();
            var setup = (SetupViewModel)model.Current;
            setup.UseAndroid = true;
            setup.TextStatus = "Your phone accepted a test message.";
            Dispatcher.UIThread.RunJobs();
            window.Measure(window.ClientSize);
            window.Arrange(new Rect(window.ClientSize));

            // Pressing the button and seeing nothing happen is what this guards against:
            // the answer has to be the next thing below the button, in the same card.
            var button = window.GetVisualDescendants().OfType<Button>()
                .Single(b => Equals(b.Content, setup.TestTextLabel));
            var answer = window.GetVisualDescendants().OfType<TextBlock>()
                .Single(t => t.Text == "Your phone accepted a test message.");
            var panel = Assert.IsAssignableFrom<Panel>(button.GetVisualParent());
            Assert.Same(panel, answer.GetVisualParent());
            Assert.Equal(panel.Children.IndexOf(button) + 1, panel.Children.IndexOf(answer));
            Assert.True(answer.IsEffectivelyVisible);
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task Setup_says_whether_it_needs_saving_without_anyone_scrolling_to_find_out() =>
        InWindow(async (window, model) =>
        {
            // Built after a signature is already saved, and with no e-mail display
            // name — the case that used to report an unsaved change nobody had made,
            // because the display name was derived from the signature on the way into
            // the comparison. The rail's own instance was built before this, so this
            // one is constructed here to see the saved settings.
            var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
            store.Save(store.Load() with { Signature = "Jonathan Allen, Thunder FC" });

            model.Current = new SetupViewModel(
                AppServices.Start(Path.Combine(_folder, "contacts.db"), store.Path),
                store, isMac: true);
            var setup = (SetupViewModel)model.Current;

            Assert.False(setup.IsDirty);
            Assert.Equal("Everything here is saved.", setup.SaveHint);

            setup.DisplayName = "Jonathan";
            Assert.True(setup.IsDirty);
            Assert.Contains("not saved", setup.SaveHint, StringComparison.Ordinal);

            setup.SaveCommand.Execute(null);
            Assert.False(setup.IsDirty);

            // Typing in any of the other fields marks it too, without each one having
            // to be wired up by hand.
            setup.GatewayUrl = "http://192.168.1.44:8080";
            Assert.True(setup.IsDirty);

            // And the Save button is not inside the part that scrolls.
            Resize(window, 1000, 700);
            var scroller = window.GetVisualDescendants().OfType<ScrollViewer>()
                .First(s => s.Extent.Height > s.Viewport.Height);
            var save = window.GetVisualDescendants().OfType<Button>()
                .First(b => Equals(b.Content, "Save"));

            Assert.False(save.GetVisualAncestors().Contains(scroller),
                "the Save button is inside the scrolling area, so it can be scrolled out of sight");
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task Numbers_and_notes_are_shown_the_way_people_read_them() =>
        InWindow(async (_, model) =>
        {
            var services = AppServices.Start(Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            var id = await SeedOneAsync(services);
            await using (var db = services.Db())
            {
                await new YoursTruly.Data.DirectoryService(db).UpdateDetailsAsync(
                    id, null, null, "Hard of hearing — call the landline.", AppServices.Today);
            }

            await model.ShowPeopleAsync();
            var row = Assert.Single(((PeopleViewModel)model.Current).Rows);

            Assert.Equal("(435) 555-0111", row.Phone);
            Assert.True(row.HasNote);
            Assert.Equal("Hard of hearing — call the landline.", row.Note);

            await model.ShowSendAsync();
            var sendRow = Assert.Single(((SendViewModel)model.Current).Rows);
            Assert.True(sendRow.HasNote);

            await sendRow.ChooseTextCommand.ExecuteAsync(null);
            Assert.Equal("(435) 555-0111", sendRow.GoesTo);

            // Ticking a second channel adds it rather than replacing the first, so the
            // row shows both addresses: this person is about to get two messages.
            await sendRow.ChooseEmailCommand.ExecuteAsync(null);
            Assert.Equal("a.ashgrove@example.com, (435) 555-0111", sendRow.GoesTo);

            // And unticking the first leaves the second alone.
            await sendRow.ChooseTextCommand.ExecuteAsync(null);
            Assert.Equal("a.ashgrove@example.com", sendRow.GoesTo);
        }, _folder);

    [Fact]
    public Task Double_clicking_a_row_opens_the_edit_pane() =>
        InWindow(async (window, model) =>
        {
            await SeedOneAsync(AppServices.Start(Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")));
            await model.ShowPeopleAsync();
            var people = (PeopleViewModel)model.Current;
            Resize(window, 1200, 800);

            Assert.Null(people.Editing);

            // The row's own Border carries the handler, so this is what a double-click
            // on any part of the row reaches.
            var row = window.GetVisualDescendants().OfType<Border>()
                .First(b => b.Classes.Contains("row") && b.DataContext is PersonRow);
            row.RaiseEvent(new Avalonia.Input.TappedEventArgs(
                Avalonia.Input.InputElement.DoubleTappedEvent, null!));

            var editor = Assert.IsType<PersonEditor>(people.Editing);
            Assert.Equal("Ashgrove, Adelaide", editor.Name);

            // And the editor shows the number in the readable form too.
            Assert.Equal("(435) 555-0111", editor.Phone);
        }, _folder);

    [Fact]
    public Task The_calls_read_the_message_out_unless_you_record_it_yourself() =>
        InWindow(async (_, model) =>
        {
            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;

            // Ready to send without recording anything, which is the common case.
            Assert.True(send.SpeakAloud);
            Assert.False(send.UseMyVoice);
            Assert.False(send.HasRecording);
            Assert.Contains("read the message out", send.VoiceStatus, StringComparison.OrdinalIgnoreCase);

            send.UseMyVoice = true;
            Assert.False(send.SpeakAloud);
            Assert.Contains("Record yourself", send.VoiceStatus, StringComparison.Ordinal);
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task Changing_the_message_throws_away_a_recording_of_the_old_wording() =>
        InWindow(async (_, model) =>
        {
            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;

            send.Body = "Dinner is Friday at 6:30.";
            send.RecordingUrl = "https://api.twilio.com/RE1.mp3";
            Assert.True(send.HasRecording);

            send.Body = "Dinner has moved to Thursday.";

            // A recording of the old wording would go out sounding confident and wrong.
            Assert.False(send.HasRecording);
            Assert.Contains("recording was cleared", send.VoiceStatus, StringComparison.Ordinal);
            await Task.CompletedTask;
        }, _folder);

    [Fact]
    public Task The_history_screen_says_so_plainly_before_anything_has_been_sent() =>
        InWindow(async (_, model) =>
        {
            await model.ShowHistoryAsync();
            var history = (HistoryViewModel)model.Current;

            Assert.True(history.IsEmpty);
            Assert.Empty(history.Batches);
            Assert.False(history.HasSelection);
            Assert.Contains("Nothing has been sent yet", history.Summary, StringComparison.Ordinal);
        }, _folder);

    [Fact]
    public Task A_past_send_can_go_to_more_people_without_repeating_it_to_those_who_have_it() =>
        InWindow(async (window, model) =>
        {
            await SeedThreeAsync();
            await using (var db = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json")).Db())
            {
                var everyone = await new DirectoryService(db).RecipientsAsync();
                Guid Id(string last) => everyone.Single(p => p.LastName == last).Id;
                db.MessageBatches.Add(new YoursTruly.Data.Entities.MessageBatch
                {
                    Subject = "Practice moved",
                    Body = "Practice is Friday at 6:30.",
                    AudienceDescription = "Everyone active (2)",
                    SentAt = new DateTimeOffset(2026, 10, 3, 18, 0, 0, TimeSpan.Zero),
                    Deliveries =
                    [
                        new() { PersonId = Id("Ashgrove"), Channel = Channel.Email, Address = "adelaide@example.com",
                                Status = YoursTruly.Data.Entities.DeliveryStatus.Sent },
                        new() { PersonId = Id("Bellweather"), Channel = Channel.Email, Address = "horatio@example.com",
                                Status = YoursTruly.Data.Entities.DeliveryStatus.Failed, Error = "Refused." },
                    ],
                });
                await db.SaveChangesAsync();
            }

            await model.ShowHistoryAsync();
            var history = (HistoryViewModel)model.Current;
            Assert.True(history.CanSendToMore);
            await history.SendToMoreCommand.ExecuteAsync(null);

            var send = Assert.IsType<SendViewModel>(model.Current);
            Assert.True(window.FindControl<RadioButton>("NavSend")!.IsChecked);
            Assert.Equal("Practice moved", send.Subject);
            Assert.Equal("Practice is Friday at 6:30.", send.Body);

            // Everyone is still there; only the one whose copy went out is unticked.
            // Horatio's failed, so he is exactly who this second send is for.
            Assert.Equal(3, send.Rows.Count);
            Assert.Equal(["Bellweather, Horatio", "Carrowmore, Ophelia"],
                send.Rows.Where(r => r.IsSelected).Select(r => r.Name));
            Assert.True(send.IsFollowUp);
            Assert.StartsWith("Left out 1 person who already got this", send.FollowUpLine, StringComparison.Ordinal);

            send.TickLeftOutCommand.Execute(null);
            Assert.All(send.Rows, r => Assert.True(r.IsSelected));
            Assert.False(send.IsFollowUp);
        }, _folder);

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a temp folder left behind harms nothing */ }
    }
}
