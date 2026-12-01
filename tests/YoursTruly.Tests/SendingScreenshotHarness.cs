using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using YoursTruly.App;
using YoursTruly.App.Sending;
using YoursTruly.App.ViewModels;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Settings;
using Xunit.Abstractions;

namespace YoursTruly.Tests;

/// <summary>Pictures of sending: the states a send passes through that the main harness
/// never reaches — part way through, asking first, stopped, blocked, the call panel,
/// Sent messages after a send that stopped — in light and dark, and at the window's
/// smallest. Kept in .screenshots/sending so the two harnesses never delete each
/// other's pictures.
///
/// Run with <c>dotnet test --filter ScreenshotHarness</c>, which takes both.</summary>
public sealed class SendingScreenshotHarness(ITestOutputHelper output)
{
    private readonly string _folder =
        Path.Combine(TestPaths.RepoRoot ?? Path.GetTempPath(), ".screenshots", "sending");

    private sealed class NoFiles : IFilePicker { public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null); }

    /// <summary>Sends nothing anywhere, and can be held part way.</summary>
    private sealed class Pretend(Channel channel, bool configured = true) : IMessageSender
    {
        public Channel Channel { get; } = channel;
        public bool IsConfigured { get; set; } = configured;
        public int Count { get; private set; }
        public Func<int, Task>? Before { get; set; }

        public async Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken ct = default)
        {
            if (Before is not null) await Before(Count);
            Count++;
            return SendOutcome.Sent($"P{Count}");
        }

        public Task<CredentialCheck> TestAsync(string address, CancellationToken ct = default) =>
            Task.FromResult(CredentialCheck.Working("fine"));
    }

    [Fact]
    public Task Photograph_sending()
    {
        // Func<Task<int>>, not Func<Task>: see ScreenshotHarness and UserInterfaceTests.InWindow.
        Func<Task<int>> shoot = async () =>
        {
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
            Directory.CreateDirectory(_folder);
            var services = AppServices.Start(
                Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            var store = new SettingsStore(services.SettingsPath);
            store.Save(store.Load() with
            {
                Signature = "Jonathan Allen, Thunder FC",
                TextVia = TextTransport.AndroidGateway,
                Email = new EmailSettings { Address = "jonathan@example.com", AppPassword = "x", DisplayName = "Jonathan Allen" },
            });
            await SeedAsync(services);

            var email = new Pretend(Channel.Email);
            var text = new Pretend(Channel.Text);
            var voice = new Pretend(Channel.Voice);
            var session = new SendSession(services, store,
                _ => new Dictionary<Channel, IMessageSender>
                {
                    [Channel.Email] = email, [Channel.Text] = text, [Channel.Voice] = voice,
                },
                wait: (_, _) => Task.CompletedTask);

            var window = new YoursTruly.App.Views.MainWindow(services, updates: null, session: session)
            {
                Width = 1400,
                Height = 900,
            };
            window.Show();
            await window.FirstScreen;
            var model = (MainWindowViewModel)window.DataContext!;

            await model.ShowSendAsync();
            var send = (SendViewModel)model.Current;
            send.Subject = "Practice moved to Friday";
            send.Body = "Practice is moved to Friday at 6:30 because of the tournament. Bring water and a ball if you can.";
            Shoot(window, "s1-send-ready");

            // Scrolled to the bottom of the compose column: the unreachable notice, the
            // summary and the button, in the order they are read.
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s1b-send-ready-scrolled");

            // Nobody chose a channel yet, for a fresh import: what it says, and the way out.
            send.SelectNoneCommand.Execute(null);
            foreach (var row in send.Rows.Where(r => r.NoChannel)) row.IsSelected = true;
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s2-send-nobody-reachable");
            send.SelectAllCommand.Execute(null);

            // Asking before a big send.
            await send.SendCommand.ExecuteAsync(null);
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s3-send-confirm");
            send.GoBackCommand.Execute(null);

            // Blocked: e-mail not set up.
            email.IsConfigured = false;
            await model.ShowSendAsync();
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s4-send-blocked");
            email.IsConfigured = true;

            // The call panel: everyone by phone call.
            await model.ShowSendAsync();
            send.SendVia = SendVia.Call;
            Shoot(window, "s5-send-calls");
            send.SendVia = SendVia.EachPersonsChoice;

            // Part way through, with Stop and the rail saying so.
            var gate = new TaskCompletionSource();
            email.Before = n => n == 4 ? gate.Task : Task.CompletedTask;
            await send.SendCommand.ExecuteAsync(null);
            var running = send.ConfirmSendCommand.ExecuteAsync(null);
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s6-sending");

            // Closing in the middle of it.
            model.MayClose();
            Shoot(window, "s7-closing-while-sending");
            model.KeepSendingCommand.Execute(null);

            // From another screen, the rail still says so.
            await model.ShowPeopleAsync();
            Shoot(window, "s8-people-while-sending");
            await model.ShowSendAsync();

            // Stopped.
            session.Stop();
            gate.SetResult();
            await running;
            email.Before = null;
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s9-send-stopped");

            // Sent messages after it: a stopped send and a failed row.
            await model.ShowHistoryAsync();
            Shoot(window, "h1-history-stopped");
            var history = (HistoryViewModel)model.Current;
            var withFailure = history.Batches.First(b => b.Batch.Failed > 0);
            await withFailure.OpenCommand.ExecuteAsync(null);
            Shoot(window, "h2-history-failed");

            // Dark.
            Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            Shoot(window, "h3-history-dark");
            await model.ShowSendAsync();
            Shoot(window, "s10-send-dark");
            Application.Current.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;

            // The window at its smallest.
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            await model.ShowSendAsync();
            Shoot(window, "s11-send-minimum");
            ScrollToEnd(window, "ComposeScroller");
            Shoot(window, "s11b-send-minimum-scrolled");
            await model.ShowHistoryAsync();
            await withFailure.OpenCommand.ExecuteAsync(null);
            Shoot(window, "h4-history-minimum");
            await model.ShowPeopleAsync();
            Shoot(window, "p1-people-minimum");

            var shots = Directory.GetFiles(_folder, "*.png");
            output.WriteLine($"FOLDER {_folder} — {shots.Length} images");
            Assert.Equal(18, shots.Length);
            Assert.All(shots, f => Assert.True(new FileInfo(f).Length > 5000, $"{f} is suspiciously small"));
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(shoot, CancellationToken.None);
    }

    private static void ScrollToEnd(Window window, string name)
    {
        window.Measure(new Size(window.Width, window.Height));
        window.Arrange(new Rect(0, 0, window.Width, window.Height));
        Dispatcher.UIThread.RunJobs();
        var scroller = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == name);
        scroller.ScrollToEnd();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>No Task.Delay: the headless dispatcher does not pump timers. A render
    /// tick is the supported way to make a frame happen.</summary>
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

    /// <summary>Fourteen made-up people: most by e-mail, some by text, a couple who
    /// chose nothing yet, one with no address for what they chose — and one earlier
    /// send with a failure in it.</summary>
    private static async Task SeedAsync(AppServices services)
    {
        await using var db = services.Db();
        var directory = new DirectoryService(db);
        var people = new (string Last, string First, string Email, string Phone, Channel[] Ways)[]
        {
            ("Ashgrove", "Adelaide", "a.ashgrove@example.com", "(435) 555-0111", [Channel.Email, Channel.Text]),
            ("Bellweather", "Horatio", "", "(435) 555-0127", [Channel.Text]),
            ("Carrowmore", "Ophelia", "o.carrowmore@example.com", "(435) 555-0133", [Channel.Email]),
            ("Denholm", "Verity", "v.denholm@example.com", "(435) 555-0140", [Channel.Text]),
            ("Eastleigh", "Cordelia", "", "(435) 555-0152", []),
            ("Fairbourne", "Jemima", "j.fairbourne@example.com", "", [Channel.Email]),
            ("Glenhaven", "Percival", "p.glenhaven@example.com", "(435) 555-0160", [Channel.Email]),
            ("Harrowfield", "Nathaniel", "", "", [Channel.Email]),
            ("Ingleby", "Rosalind", "r.ingleby@example.com", "(435) 555-0171", [Channel.Email]),
            ("Jessamy", "Tobias", "t.jessamy@example.com", "", [Channel.Email]),
            ("Kettering", "Wilhelmina", "", "(435) 555-0183", []),
            ("Lockwood", "Barnaby", "b.lockwood@example.com", "(435) 555-0190", [Channel.Email]),
            ("Merriweather", "Clementine", "c.merriweather@example.com", "(435) 555-0194", [Channel.Email]),
            ("Northcote", "Ambrose", "a.northcote@example.com", "(435) 555-0198", [Channel.Text]),
        };

        var ids = new List<Guid>();
        foreach (var (last, first, address, phone, ways) in people)
        {
            var id = await directory.AddPersonAsync(last, first, address, phone, null, AppServices.Today);
            await directory.SetPreferredChannelsAsync(id, ChannelSet.Of(ways));
            ids.Add(id);
        }

        var at = new DateTimeOffset(2026, 10, 3, 18, 42, 0, TimeSpan.Zero);
        db.MessageBatches.Add(new YoursTruly.Data.Entities.MessageBatch
        {
            Subject = "Tournament kit",
            Body = Signature.Compose("Kit is being handed out on Thursday at 6.", "Jonathan Allen, Thunder FC"),
            AudienceDescription = "Everyone active (4)",
            CreatedAt = at,
            SentAt = at,
            Deliveries =
            [
                Delivery(ids[0], Channel.Email, "a.ashgrove@example.com", at, YoursTruly.Data.Entities.DeliveryStatus.Sent),
                Delivery(ids[2], Channel.Email, "o.carrowmore@example.com", at, YoursTruly.Data.Entities.DeliveryStatus.Failed,
                    "Gmail refused this address. Check it is typed correctly."),
                Delivery(ids[3], Channel.Text, "+14355550140", at, YoursTruly.Data.Entities.DeliveryStatus.Pending,
                    "The send was stopped while this one was being sent, so it may or may not have gone."),
                Delivery(ids[4], Channel.None, "", at, YoursTruly.Data.Entities.DeliveryStatus.Skipped,
                    "Nobody has chosen how to contact this person yet."),
            ],
        });
        await db.SaveChangesAsync();
    }

    private static YoursTruly.Data.Entities.MessageDelivery Delivery(
        Guid person, Channel channel, string address, DateTimeOffset at,
        YoursTruly.Data.Entities.DeliveryStatus status, string? error = null) =>
        new()
        {
            PersonId = person, Channel = channel, Address = address, Error = error, Status = status,
            SentAt = status is YoursTruly.Data.Entities.DeliveryStatus.Sent ? at : null,
        };
}
