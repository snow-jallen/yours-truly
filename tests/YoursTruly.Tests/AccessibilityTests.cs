using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YoursTruly.App;
using YoursTruly.App.ViewModels;
using YoursTruly.App.Views;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>What a screen reader would say, asked of the real screens. A button that
/// says nothing, or "Edit" four hundred times over, passes every test of what it does
/// and is still useless to somebody who cannot see it.</summary>
public sealed class AccessibilityTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-a11y-{Guid.NewGuid():N}");

    private sealed class NoFiles : IFilePicker { public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null); }

    /// <summary>See UserInterfaceTests.InWindow for why this returns a value.</summary>
    private Task InWindow(Func<MainWindow, MainWindowViewModel, AppServices, Task> body, int people = 3)
    {
        Func<Task<int>> action = async () =>
        {
            Directory.CreateDirectory(_folder);
            var services = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            await SeedAsync(services, people);
            var window = new MainWindow(services) { Width = 1400, Height = 900 };
            window.Show();
            await window.FirstScreen;
            await body(window, (MainWindowViewModel)window.DataContext!, services);
            window.Close();
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(action, CancellationToken.None);
    }

    private static async Task SeedAsync(AppServices services, int count)
    {
        await using var db = services.Db();
        var directory = new DirectoryService(db);
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
            ids.Add(await directory.AddPersonAsync(
                $"Ashgrove{i:D2}", "Rowan", $"rowan{i}@example.com", $"(435) 555-{i:D4}", null, AppServices.Today));
        if (ids.Count > 0) await new GroupService(db).SaveMembersAsync("Choir", ids.Take(2));
    }

    private static void Settle(Window window)
    {
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>Every control somebody can operate, on screen now, under
    /// <paramref name="root"/>, with what a screen reader would call it.</summary>
    private static List<(Control Control, string Name)> Operable(Visual root) =>
        [.. root.GetVisualDescendants().OfType<Control>()
            .Where(c => c is Button or ToggleButton or CheckBox or TextBox or ComboBox or DropDownButton or ProgressBar or RadioButton)
            .Where(c => c is not ToggleButton { Parent: ComboBox })
            .Where(c => c.IsEffectivelyVisible && c.GetVisualAncestors().OfType<ScrollBar>().FirstOrDefault() is null)
            .Where(c => c.TemplatedParent is null)
            .Select(c => (c, ControlAutomationPeer.CreatePeerForElement(c).GetName() ?? ""))];

    private static void EveryoneIsNamed(Visual root, string screen)
    {
        var unnamed = Operable(root).Where(x => string.IsNullOrWhiteSpace(x.Name))
            .Select(x => $"{x.Control.GetType().Name} {x.Control.Name}")
            .ToList();
        Assert.True(unnamed.Count == 0, $"{screen}: unnamed {string.Join(", ", unnamed)}");
    }

    [Fact]
    public Task Every_control_on_people_groups_changes_and_setup_says_what_it_is() =>
        InWindow(async (window, model, services) =>
        {
            await model.ShowPeopleAsync();
            Settle(window);
            EveryoneIsNamed(window, "People");

            ((PeopleViewModel)model.Current).AddPersonCommand.Execute(null);
            Settle(window);
            EveryoneIsNamed(window, "People, adding");

            await model.ShowGroupsAsync();
            Settle(window);
            EveryoneIsNamed(window, "Groups");

            await model.ShowChangesAsync();
            Settle(window);
            EveryoneIsNamed(window, "Changes");

            model.ShowSetup();
            var setup = (SetupViewModel)model.Current;
            foreach (var route in (Action[])[() => setup.UseBlueBubbles = true, () => setup.UseAndroid = true,
                         () => setup.UseMacRelay = true, () => setup.UseTwilioForText = true])
            {
                route();
                Settle(window);
                EveryoneIsNamed(window, "Setup");
            }
        });

    [Fact]
    public Task Every_control_on_the_import_and_no_list_screens_says_what_it_is() =>
        InWindow(async (window, model, services) =>
        {
            var file = Path.Combine(_folder, "roster.pdf");
            File.WriteAllBytes(file, SyntheticRoster.Table());
            var importing = new ImportViewModel(
                services, new NoFiles(), new SettingsStore(services.SettingsPath), (_, _) => { }, () => Task.CompletedTask);
            await importing.LoadAsync(file);
            model.Current = importing;
            Settle(window);
            EveryoneIsNamed(window, "Import");

            model.Current = new NoListViewModel(() => Task.CompletedTask, () => Task.CompletedTask,
                () => Task.CompletedTask, _ => Task.CompletedTask)
            {
                Known = [new SavedList("Soccer team", Path.Combine(_folder, "soccer.db"))],
            };
            Settle(window);
            EveryoneIsNamed(window, "No list");
        });

    [Fact]
    public Task The_left_of_send_says_what_each_control_is_and_whose_it_is() =>
        InWindow(async (window, model, _) =>
        {
            await model.ShowSendAsync();
            Settle(window);
            var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SendSearch");
            var left = search.GetVisualAncestors().OfType<Grid>().First(g => g.RowDefinitions.Count == 4);
            EveryoneIsNamed(left, "Send, left column");

            var chips = Operable(left).Where(x => x.Control is ToggleButton { Classes: var c } && c.Contains("email"))
                .Select(x => x.Name).ToList();
            Assert.Equal(3, chips.Count);
            Assert.Equal(chips.Count, chips.Distinct().Count());
            Assert.Contains("Email Rowan Ashgrove00", chips);
        });

    /// <summary>"Edit", "Edit", "Edit" is three buttons nobody can tell apart without
    /// seeing which row each is on.</summary>
    [Fact]
    public Task Buttons_on_rows_name_the_person_they_belong_to() =>
        InWindow(async (window, model, _) =>
        {
            await model.ShowPeopleAsync();
            Settle(window);
            var edits = Operable(window).Where(x => x.Control is Button { Content: "Edit" }).Select(x => x.Name).ToList();
            Assert.Equal(3, edits.Count);
            Assert.Equal(3, edits.Distinct().Count());
            Assert.Contains("Edit Rowan Ashgrove01", edits);

            var chips = Operable(window).Where(x => x.Control is ToggleButton { Content: "Call" }).ToList();
            Assert.All(chips, c => Assert.StartsWith("Phone call Rowan", c.Name, StringComparison.Ordinal));

            await model.ShowGroupsAsync();
            Settle(window);
            var takeOut = Operable(window).Where(x => x.Control is Button { Content: "Take out" }).Select(x => x.Name).ToList();
            Assert.Equal(2, takeOut.Count);
            Assert.Equal(2, takeOut.Distinct().Count());
        });

    /// <summary>Fifty people at three stops each was a hundred and fifty presses of Tab
    /// between the search box and the message. The list is one stop now.</summary>
    [Fact]
    public Task Tab_gets_from_the_search_box_to_the_message_quickly() =>
        InWindow(async (window, model, _) =>
        {
            await model.ShowSendAsync();
            Settle(window);
            var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SendSearch");
            search.Focus();
            Dispatcher.UIThread.RunJobs();

            var presses = 0;
            while (presses < 20)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
                presses++;
                if (window.FocusManager?.GetFocusedElement() is TextBox { AcceptsReturn: true }) break;
            }

            Assert.True(window.FocusManager?.GetFocusedElement() is TextBox { AcceptsReturn: true },
                $"still not at the message after {presses} presses");
        }, people: 50);

    /// <summary>The sort order is something you can see and something that is said.</summary>
    [Fact]
    public Task A_sorted_heading_says_which_way() =>
        InWindow(async (window, model, _) =>
        {
            await model.ShowPeopleAsync();
            Settle(window);
            var people = (PeopleViewModel)model.Current;
            Assert.Equal("NAME ▲", people.Headers.Name);
            Assert.Equal("Name, sorted A to Z", people.Headers.NameSpoken);

            people.SortByCommand.Execute("name");
            Assert.Equal("Name, sorted Z to A", people.Headers.NameSpoken);
            Assert.Equal("Ashgrove02, Rowan", people.Rows[0].Name);
        });

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a temp folder left behind harms nothing */ }
    }
}
