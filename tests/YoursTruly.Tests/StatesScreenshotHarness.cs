using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YoursTruly.App;
using YoursTruly.App.ViewModels;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;
using Xunit.Abstractions;

namespace YoursTruly.Tests;

/// <summary>The states of the screens that are not the happy path, photographed into
/// .screenshots/states: the smallest window, the larger text sizes, the panels that open,
/// the questions the import screen asks, the empty lists, and what failure looks like.
/// Each is a layout that only appears when something particular is true, which is
/// exactly why nobody looks at it until a user does.</summary>
public sealed class StatesScreenshotHarness(ITestOutputHelper output)
{
    private readonly string _folder =
        Path.Combine(TestPaths.RepoRoot ?? Path.GetTempPath(), ".screenshots", "states");

    private sealed class NoFiles : IFilePicker { public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null); }

    [Fact]
    public Task Photograph_the_other_states()
    {
        // Func<Task<int>>, not Func<Task>: see ScreenshotHarness and UserInterfaceTests.InWindow.
        Func<Task<int>> shoot = async () =>
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
            Directory.CreateDirectory(_folder);

            // Settings that could not be read, so Setup's banner is in a picture.
            File.WriteAllText(Path.Combine(_folder, "settings.json"), "{ not json at all");
            var services = AppServices.Start(
                Path.Combine(_folder, "soccer-team.db"), Path.Combine(_folder, "settings.json"));
            var store = new SettingsStore(services.SettingsPath);
            store.Save(store.Load() with { Signature = "Jonathan Allen, Thunder FC" });

            // An empty list first: People and Groups with nobody in them.
            var window = new YoursTruly.App.Views.MainWindow(services) { Width = 1400, Height = 900 };
            window.Show();
            await window.FirstScreen;
            var model = (MainWindowViewModel)window.DataContext!;
            await model.ShowPeopleAsync(); Shoot(window, "people-empty");
            await model.ShowGroupsAsync(); Shoot(window, "groups-empty");

            await SeedAsync(services);
            await model.ShowPeopleAsync(); Shoot(window, "people-long-row");

            var people = (PeopleViewModel)model.Current;
            people.AddPersonCommand.Execute(null);
            Shoot(window, "people-add");
            people.Editing!.Email = "verity.example.com";
            Shoot(window, "people-add-bad-email");
            people.Editing!.CancelCommand.Execute(null);
            people.Rows.First(r => r.Person.AddedByHand).EditCommand.Execute(null);
            Shoot(window, "people-edit-hand-added");
            people.Editing!.CancelCommand.Execute(null);

            await model.ShowChangesAsync(); Shoot(window, "changes");

            // The smallest window the app allows.
            Resize(window, 900, 540);
            await model.ShowPeopleAsync(); Shoot(window, "min-people");
            ((PeopleViewModel)model.Current).Rows[0].EditCommand.Execute(null);
            Shoot(window, "min-people-editing");
            ((PeopleViewModel)model.Current).Editing?.CancelCommand.Execute(null);
            await model.ShowSendAsync(); Shoot(window, "min-send");
            await model.ShowGroupsAsync(); Shoot(window, "min-groups");
            model.ShowSetup(); Shoot(window, "min-setup");
            var importing = await RosterAsync(services, store);
            model.Current = importing; Shoot(window, "min-import");
            Resize(window, 1400, 900);

            // Bigger words, at an ordinary laptop's size.
            Resize(window, 1280, 800);
            Looks.Apply(TextSize.Largest);
            await model.ShowPeopleAsync(); Shoot(window, "text-largest-people");
            await model.ShowSendAsync(); Shoot(window, "text-largest-send");
            Looks.Apply(TextSize.Larger);
            model.ShowSetup(); Shoot(window, "text-larger-setup");
            Looks.Apply(TextSize.Normal);
            Resize(window, 1400, 900);

            // Setup with the banner, unsaved accounts, and one test that worked and one
            // that did not.
            model.ShowSetup();
            var setup = (SetupViewModel)model.Current;
            setup.EmailAddress = "jonathan@example.com";
            setup.EmailOk = true;
            setup.EmailStatus = "Sent. Check jonathan@example.com — it should arrive within a minute.";
            setup.UseAndroid = true;
            setup.GatewayUrl = "http://192.168.1.44:8080";
            setup.TextFailed = true;
            setup.TextStatus = "Your phone did not answer at http://192.168.1.44:8080. Check it is awake, on the same Wi-Fi, and that SMS Gateway shows Online.";
            Shoot(window, "setup-banner-and-unsaved");
            window.GetVisualDescendants().OfType<Button>()
                .First(b => Equals(b.Content, "Text myself through my phone")).BringIntoView();
            Shoot(window, "setup-test-results");
            setup.StartRemovingCommand.Execute(null);
            window.GetVisualDescendants().OfType<Button>()
                .First(b => Equals(b.Content, "Yes, remove them")).BringIntoView();
            Shoot(window, "setup-remove-confirm");
            setup.KeepAccountsCommand.Execute(null);

            // The import screen before a file, after a file it could not read, and with a
            // plan that has everything to say.
            var waiting = new ImportViewModel(services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
            model.Current = waiting; Shoot(window, "import-open-a-file");

            var junk = Path.Combine(_folder, "not-really.pdf");
            File.WriteAllText(junk, "This is a text file wearing a PDF's name.");
            var failing = new ImportViewModel(services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
            await failing.LoadAsync(junk);
            model.Current = failing; Shoot(window, "import-read-failure");

            var noting = await RosterAsync(services, store);
            noting.AmbiguousNote = "2 people share a name with more than one person on your list and were left alone — check them on People: Rowan Ashgrove.";
            noting.RenameNotes = ["Maybe the same person: Jane Smith → Jane Doe (same e-mail address)"];
            noting.ReadNotes = ["3 birthdays couldn’t be read and were left as they were.",
                "1 person had more than one e-mail address in one cell; the first was used."];
            noting.DeactivationQuestion = "This file is missing 380 of the 412 people on ‘Soccer team’. Is it the whole list?";
            model.Current = noting; Shoot(window, "import-plan-notes");
            window.GetVisualDescendants().OfType<Button>()
                .First(b => Equals(b.Content, "Yes, mark them no longer listed")).BringIntoView();
            Shoot(window, "import-deactivation-question");

            Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            var dark = await RosterAsync(services, store);
            model.Current = dark; Shoot(window, "import-dark");
            await model.ShowGroupsAsync(); Shoot(window, "groups-dark");
            Avalonia.Application.Current.RequestedThemeVariant = Looks.HighContrast;
            await model.ShowPeopleAsync(); Shoot(window, "people-high-contrast");
            Avalonia.Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;

            model.ShowFailure("Something went wrong, and what you were doing may not have finished. If it keeps happening, copy the log from Setup and send it to whoever helps you.");
            Shoot(window, "screen-failed");

            var shots = Directory.GetFiles(_folder, "*.png");
            output.WriteLine($"FOLDER {_folder} — {shots.Length} images");
            Assert.Equal(27, shots.Length);
            Assert.All(shots, f => Assert.True(new FileInfo(f).Length > 5000, $"{f} is suspiciously small"));
            window.Close();
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(shoot, CancellationToken.None);
    }

    private async Task<ImportViewModel> RosterAsync(AppServices services, SettingsStore store)
    {
        var path = Path.Combine(_folder, "spring-roster.pdf");
        File.WriteAllBytes(path, SyntheticRoster.Table());
        var import = new ImportViewModel(services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
        await import.LoadAsync(path);
        return import;
    }

    private static async Task SeedAsync(AppServices services)
    {
        await using var db = services.Db();
        var directory = new DirectoryService(db);
        // The long ones a layout has to survive: a double-barrelled name with a middle
        // name, and an address at a long domain.
        await directory.AddPersonAsync("Featherstonehaugh-Montgomery", "Wilhelmina Josephine",
            "wilhelmina.featherstonehaugh-montgomery@northern-district-soccer.example.org",
            "(435) 555-0177", "Prefers a call after six", AppServices.Today);
        await directory.AddPersonAsync("Ashgrove", "Rowan", "r.ashgrove@example.com", "555-0111", null,
            AppServices.Today, areaCode: "435");
        await directory.AddPersonAsync("Bellweather", "Horatio", null, "(435) 555-0127", null, AppServices.Today);
    }

    private static void Resize(Window window, double width, double height)
    {
        window.Width = width;
        window.Height = height;
    }

    /// <summary>A render tick rather than a delay: the headless dispatcher does not pump
    /// timers. See ScreenshotHarness.Shoot.</summary>
    private void Shoot(Window window, string name)
    {
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();

        var frame = window.CaptureRenderedFrame()
            ?? throw new InvalidOperationException($"nothing rendered for {name}");
        var path = Path.Combine(_folder, $"{name}.png");
        frame.Save(path, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        output.WriteLine($"SHOT {path}");
    }
}
