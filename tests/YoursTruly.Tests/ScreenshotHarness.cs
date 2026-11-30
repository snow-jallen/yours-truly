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

/// <summary>Drives the real window with rendering turned on and writes a picture of
/// each screen into .screenshots at the repository root.
///
/// This exists because a window that lays out wrongly still passes every assertion you
/// can write about it. Within minutes of the first capture it turned up a search box
/// overflowing off the left of the screen, an address column clipped at the card edge,
/// a header whose columns did not match the rows beneath it, and every subtitle centred
/// instead of sitting under its heading — none of which 258 tests had noticed.</summary>
public sealed class ScreenshotHarness(ITestOutputHelper output) : IDisposable
{
    private readonly string _folder =
        Path.Combine(TestPaths.RepoRoot ?? Path.GetTempPath(), ".screenshots");

    private sealed class NoFiles : IFilePicker { public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null); }
    private sealed class NoClipboard : IClipboardWriter { public Task CopyAsync(string t) => Task.CompletedTask; }

    [Fact]
    public Task Photograph_every_screen()
    {
        // The lambda has to return a value. Dispatch has three overloads, and an async
        // lambda with none has natural type Func<Task>, which binds to Func<TResult>
        // with TResult inferred as Task itself — that overload wraps the call in
        // Task.FromResult, so the inner task is handed back as an inert result nobody
        // awaits, and everything after the first await that genuinely yields is
        // silently abandoned. It cost a screenshot that stopped being taken and a test
        // that went on passing. Func<Task<int>> binds to the overload that forwards the
        // real task. The same trap is written up in UserInterfaceTests.InWindow.
        Func<Task<int>> shoot = async () =>
        {
        // Only this harness's own files: SendingScreenshotHarness keeps its pictures in a
        // folder of their own under this one, and may have run first.
        Directory.CreateDirectory(_folder);
        foreach (var file in Directory.GetFiles(_folder)) File.Delete(file);
        var services = AppServices.Start(
            Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));

        await SeedAsync(services);

        var store = new SettingsStore(services.SettingsPath);
        // An e-mail account too, so the Gmail quota bar is in the picture. It only
        // appears once there is an address to have a limit, and a panel nobody
        // photographs is a panel nobody notices is laid out wrongly — this one first
        // went out with its label and its number drawn on top of each other.
        store.Save(store.Load() with
        {
            Signature = "Jonathan Allen, Thunder FC",
            Email = new YoursTruly.Messaging.Settings.EmailSettings
            {
                Address = "jonathan@example.com",
                AppPassword = "xxxx xxxx xxxx xxxx",
                DisplayName = "Jonathan Allen",
            },
        });

        var window = new YoursTruly.App.Views.MainWindow(services);
        window.Width = 1400;
        window.Height = 900;
        window.Show();

        var model = (MainWindowViewModel)window.DataContext!;

        // Seeded people make the window open on Send; wait for that, then walk round.
        await window.FirstScreen;
        await model.ShowPeopleAsync(); Shoot(window, "2-people");
        await model.ShowSendAsync();
        ((SendViewModel)model.Current).Body = "Practice is this Friday, 6:30 at the field. Bring a ball if you can.";
        Shoot(window, "3-send");

        // Two groups ticked and the picker open, so the flyout of ticks is in a picture.
        var sending = (SendViewModel)model.Current;
        foreach (var pick in sending.GroupPicks) pick.IsTicked = true;
        var picker = window.GetVisualDescendants().OfType<DropDownButton>().Single(b => b.Name == "GroupPicker");
        picker.Flyout!.ShowAt(picker);
        Shoot(window, "3b-send-groups");
        picker.Flyout.Hide();
        sending.ClearFiltersCommand.Execute(null);
        await model.ShowChangesAsync(); Shoot(window, "4-changes");
        await model.ShowHistoryAsync(); Shoot(window, "5-history");

        // Sending that message on to more people: Send opens with it filled in and
        // whoever already has it unticked, with a line saying why.
        var history = (HistoryViewModel)model.Current;
        await history.SendToMoreCommand.ExecuteAsync(null);
        Shoot(window, "5b-send-to-more");
        ((SendViewModel)model.Current).TickLeftOutCommand.Execute(null);
        model.ShowSetup(); Shoot(window, "6-setup");

        // The iPhone-through-BlueBubbles route, scrolled to, with its two boxes filled.
        var setup = (SetupViewModel)model.Current;
        setup.UseBlueBubbles = true;
        setup.BlueBubblesUrl = "http://office-mac:1234";
        setup.BlueBubblesPassword = "correct horse battery";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.PlaceholderText == "http://office-mac:1234").BringIntoView();
        Shoot(window, "6c-setup-bluebubbles");

        // Through Yours Truly on a Mac, from the asking side.
        setup.UseMacRelay = true;
        setup.MacRelayAddress = "http://office-mac:47474";
        setup.MacRelayKey = "ABCDE-FGHJK-MNPQR-STUVW-XYZ23";
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<TextBox>()
            .Single(t => t.PlaceholderText == "http://office-mac:47474").BringIntoView();
        Shoot(window, "6d-setup-mac-relay");
        setup.UseTwilioForText = true;

        // And the Mac's own side, switched on — only ever shown on a Mac, so built
        // here as a Mac would build it, with a stand-in for the login item.
        var onMac = new SetupViewModel(services, store, isMac: true, relayAgent: new PretendLoginItem());
        model.Current = onMac;
        onMac.TurnOnRelayCommand.Execute(null);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.GetVisualDescendants().OfType<Button>()
            .First(b => Equals(b.Content, "Make a new key")).BringIntoView();
        Shoot(window, "6e-setup-relay-host");
        model.ShowSetup();

        // The dark palette, on the two screens with the most of it showing.
        Avalonia.Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Shoot(window, "6b-setup-dark");
        await model.ShowPeopleAsync(); Shoot(window, "2b-people-dark");
        Avalonia.Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;

        await model.ShowPeopleAsync();
        var people = (PeopleViewModel)model.Current;
        people.Group = people.GroupOptions.Single(o => o.Name == "Activities committee");
        people.Rows[0].EditCommand.Execute(null);
        Shoot(window, "7-people-group");

        await model.ShowGroupsAsync(); Shoot(window, "9-groups");

        await model.ShowSendAsync();
        var send = (SendViewModel)model.Current;
        send.StartSavingGroupCommand.Execute(null);
        send.NewGroupName = "Coaches";
        Shoot(window, "8-send-save-group");

        // The import screen, which has no place on the rail: it is reached from the
        // People screen and hands the user straight back.
        await model.ShowPeopleAsync();
        var importing = new ImportViewModel(
            services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
        await importing.LoadAsync(Roster(services));
        model.Current = importing;
        Shoot(window, "1-import");

        // And the same screen refusing a file it could not read. This one is worth a
        // picture of its own: it is a wall of warning text where there is normally a
        // table, and it is the screen nobody sees until something has gone wrong.
        var unreadable = Path.Combine(_folder, "unreadable.pdf");
        File.WriteAllBytes(unreadable, SyntheticRoster.Nameless());
        var refusing = new ImportViewModel(
            services, new NoFiles(), store, (_, _) => { }, () => Task.CompletedTask);
        await refusing.LoadAsync(unreadable);
        model.Current = refusing;
        Shoot(window, "1b-import-unreadable");

        // What somebody sees on a fresh install, before there is any list at all. A
        // window of its own, built from services with no list open, so the rail says
        // what it really says then — this used to be the no-list screen pasted into a
        // window that had one, which is a picture of a state that cannot happen.
        var freshFolder = Path.Combine(_folder, "fresh");
        Directory.CreateDirectory(freshFolder);
        var freshSettings = new SettingsStore(Path.Combine(freshFolder, "settings.json"));
        freshSettings.Save(new AppSettings
        {
            Lists = [new SavedList("Soccer team", Path.Combine(freshFolder, "soccer-team.db"))],
        });
        var fresh = AppServices.Start(settingsPath: freshSettings.Path);
        Assert.False(fresh.HasList);
        var empty = new YoursTruly.App.Views.MainWindow(fresh) { Width = 1400, Height = 900 };
        empty.Show();
        await empty.FirstScreen;
        Shoot(empty, "0-no-list");
        empty.Close();

        var shots = Directory.GetFiles(_folder, "*.png");
        output.WriteLine($"FOLDER {_folder} — {shots.Length} images");
        Assert.Equal(18, shots.Length);
        Assert.All(shots, f => Assert.True(new FileInfo(f).Length > 5000, $"{f} is suspiciously small"));
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(shoot, CancellationToken.None);
    }

    /// <summary>No Task.Delay here: the headless dispatcher does not pump timers, so a
    /// delay never resumes and the whole run stops silently. A render tick is the
    /// supported way to make a frame happen.</summary>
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
        output.WriteLine($"SHOT {path} {new FileInfo(path).Length} bytes");
    }

    /// <summary>A file to photograph the import screen against, written next to the
    /// screenshots rather than committed.</summary>
    private string Roster(AppServices services)
    {
        var path = Path.Combine(_folder, "spring-roster.pdf");
        File.WriteAllBytes(path, SyntheticRoster.Table());
        return path;
    }

    private static async Task SeedAsync(AppServices services)
    {
        await using var db = services.Db();
        var directory = new DirectoryService(db);
        var people = new[]
        {
            ("Ashgrove", "Adelaide", "a.ashgrove@example.com", "(435) 555-0111"),
            ("Bellweather", "Horatio", "", "(435) 555-0127"),
            ("Carrowmore", "Ophelia", "o.carrowmore@example.com", "(435) 555-0133"),
            ("Denholm", "Verity", "v.denholm@example.com", "(435) 555-0140"),
            ("Eastleigh", "Cordelia", "", "(435) 555-0152"),
            ("Fairbourne", "Jemima", "j.fairbourne@example.com", ""),
            ("Glenhaven", "Percival", "p.glenhaven@example.com", "(435) 555-0160"),
            ("Harrowfield", "Nathaniel", "", "(435) 555-0166"),
        };
        var ids = new List<Guid>();
        foreach (var (last, first, email, phone) in people)
            ids.Add(await directory.AddPersonAsync(last, first, email, phone, null, AppServices.Today));

        // A couple of people with more than one channel ticked, so the chips in the
        // photograph show what several at once actually looks like.
        await directory.SetPreferredChannelsAsync(ids[0],
            YoursTruly.Core.Domain.ChannelSet.Of(
                YoursTruly.Core.Domain.Channel.Email, YoursTruly.Core.Domain.Channel.Text));
        await directory.SetPreferredChannelsAsync(ids[3],
            YoursTruly.Core.Domain.ChannelSet.Of(YoursTruly.Core.Domain.Channel.Text));

        await new GroupService(db).SaveMembersAsync("Activities committee", [ids[0], ids[3], ids[6]]);
        // A second group overlapping the first, so the People list shows somebody in
        // two groups at once as well as somebody in one.
        await new GroupService(db).SaveMembersAsync("Choir", [ids[0], ids[2]]);

        // One message already sent, so Sent Messages has something in it and "Send
        // this to more people" has something to start from. Written straight into the
        // record rather than sent, since nothing here can send. Two copies went out,
        // one failed, and the rest of the list was not included at all.
        var signed = YoursTruly.Core.Domain.Signature.Compose(
            "Practice is moved to Thursday at 6:30 because of the tournament. Bring water.",
            "Jonathan Allen, Thunder FC");
        var at = new DateTimeOffset(2026, 10, 3, 18, 42, 0, TimeSpan.Zero);
        db.MessageBatches.Add(new YoursTruly.Data.Entities.MessageBatch
        {
            Subject = "Practice moved to Thursday",
            Body = signed,
            AudienceDescription = "Activities committee (3)",
            CreatedAt = at,
            SentAt = at,
            Deliveries =
            [
                Delivery(ids[0], YoursTruly.Core.Domain.Channel.Email, "a.ashgrove@example.com", at),
                Delivery(ids[0], YoursTruly.Core.Domain.Channel.Text, "+14355550111", at),
                Delivery(ids[3], YoursTruly.Core.Domain.Channel.Text, "+14355550140", at),
                Delivery(ids[6], YoursTruly.Core.Domain.Channel.Email, "p.glenhaven@example.com", at,
                    "Gmail refused this address. Check it is typed correctly."),
            ],
        });
        await db.SaveChangesAsync();

        // A couple of corrections, so the changes-since-import screen has rows in it.
        // Everybody here was added by hand, so every detail is one a file does not have.
        await directory.UpdateDetailsAsync(
            ids[1], "h.bellweather@example.com", null, null, AppServices.Today);
    }

    private static YoursTruly.Data.Entities.MessageDelivery Delivery(
        Guid person, YoursTruly.Core.Domain.Channel channel, string address, DateTimeOffset at, string? error = null) =>
        new()
        {
            PersonId = person, Channel = channel, Address = address, SentAt = at, Error = error,
            Status = error is null
                ? YoursTruly.Data.Entities.DeliveryStatus.Sent
                : YoursTruly.Data.Entities.DeliveryStatus.Failed,
        };

    public void Dispose() { }

    private sealed class PretendLoginItem : YoursTruly.App.Relay.IRelayAgent
    {
        public bool IsSupported => true;
        public bool IsOn { get; private set; }
        public void TurnOn() => IsOn = true;
        public void TurnOff() => IsOn = false;
        public void Restart() { }
        public void EnsureRunning() { }
    }
}
