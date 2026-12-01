using YoursTruly.App;
using YoursTruly.App.Sending;
using YoursTruly.App.ViewModels;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>The Send screen and the send it starts, end to end against a real list,
/// with stand-in senders so nothing reaches a provider.</summary>
public sealed class SendingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-sending-{Guid.NewGuid():N}");

    private sealed class NoFiles : IFilePicker
    {
        public Task<string?> PickPdfAsync() => Task.FromResult<string?>(null);
    }

    private sealed class NoClipboard : IClipboardWriter
    {
        public Task CopyAsync(string text) => Task.CompletedTask;
    }

    /// <summary>Records every message and answers "sent" — after <see cref="Before"/>,
    /// which a test uses to hold a send part way or stop it at an exact point.</summary>
    private sealed class FakeSender(Channel channel, bool configured = true) : IMessageSender
    {
        public Channel Channel { get; } = channel;
        public bool IsConfigured { get; } = configured;
        public List<(string Address, OutgoingMessage Message)> Sent { get; } = [];
        public Func<int, Task>? Before { get; set; }

        public async Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken ct = default)
        {
            if (Before is not null) await Before(Sent.Count);
            Sent.Add((address, message));
            return SendOutcome.Sent($"ID{Sent.Count}");
        }

        public Task<CredentialCheck> TestAsync(string address, CancellationToken ct = default) =>
            Task.FromResult(CredentialCheck.Working("fine"));
    }

    private sealed class Rig
    {
        public required AppServices Services { get; init; }
        public required SettingsStore Store { get; init; }
        public required FakeSender Email { get; init; }
        public required FakeSender Text { get; init; }
        public required SendSession Session { get; init; }
        public required MainWindowViewModel Model { get; init; }
        public SendViewModel Send => (SendViewModel)Model.Current;
    }

    /// <summary>A real list with these people in it, a signature, and stand-in senders.
    /// Run on the UI thread, with a Func&lt;Task&lt;int&gt;&gt; for the reason written up in
    /// UserInterfaceTests.InWindow: an async lambda with no value is never awaited.</summary>
    private Task With(Func<Rig, Task> body, int people = 3, bool signed = true, bool emailSetUp = true,
        IUpdates? updates = null, Channel channel = Channel.Email)
    {
        Func<Task<int>> run = async () =>
        {
            Directory.CreateDirectory(_folder);
            var services = AppServices.Start(Path.Combine(_folder, "contacts.db"), Path.Combine(_folder, "settings.json"));
            var store = new SettingsStore(services.SettingsPath);
            store.Save(store.Load() with
            {
                Signature = signed ? "Jonathan Allen, Thunder FC" : "",
                Email = new EmailSettings { Address = "me@example.com", AppPassword = "x" },
                Twilio = new TwilioSettings { TestNumber = "+14355550199" },
            });

            await using (var db = services.Db())
            {
                var directory = new DirectoryService(db);
                for (var i = 0; i < people; i++)
                {
                    var id = await directory.AddPersonAsync($"Person{i:00}", "Pat", $"p{i}@example.com",
                        $"(435) 555-01{i:00}", null, AppServices.Today);
                    await directory.SetPreferredChannelsAsync(id, ChannelSet.Of(channel));
                }
            }

            var email = new FakeSender(Channel.Email, emailSetUp);
            var text = new FakeSender(Channel.Text);
            var session = new SendSession(services, store,
                _ => new Dictionary<Channel, IMessageSender> { [Channel.Email] = email, [Channel.Text] = text },
                wait: (_, _) => Task.CompletedTask);
            var model = new MainWindowViewModel(services, new NoFiles(), new NoClipboard(), updates, session);
            await model.ShowSendAsync();

            await body(new Rig
            {
                Services = services, Store = store, Email = email, Text = text, Session = session, Model = model,
            });
            return 0;
        };
        return HeadlessApp.Session.Value.Dispatch(run, CancellationToken.None);
    }

    [Fact]
    public Task A_send_goes_from_the_session_and_says_how_it_went() => With(async rig =>
    {
        rig.Send.Subject = "Practice";
        rig.Send.Body = "Practice is Friday.";
        Assert.True(rig.Send.CanSend);

        await rig.Send.SendCommand.ExecuteAsync(null);

        Assert.Equal(3, rig.Email.Sent.Count);
        Assert.All(rig.Email.Sent, s => Assert.EndsWith("— Jonathan Allen, Thunder FC", s.Message.Body, StringComparison.Ordinal));
        Assert.Equal("Sent 3 messages to 3 people.", rig.Session.ResultLine);
        Assert.Equal(Tone.Good, rig.Session.ResultTone);
        Assert.True(rig.Session.ResultIsGood);
        Assert.False(rig.Session.IsSending);
    });

    /// <summary>The send belongs to the window. Leaving the screen, or anything that
    /// rebuilds it, must not orphan it or let a second one start beside it.</summary>
    [Fact]
    public Task A_running_send_outlives_the_screen_and_there_is_only_ever_one() => With(async rig =>
    {
        var gate = new TaskCompletionSource();
        rig.Email.Before = n => n == 1 ? gate.Task : Task.CompletedTask;
        rig.Send.Body = "Practice is Friday.";

        var running = rig.Send.SendCommand.ExecuteAsync(null);
        Assert.True(rig.Session.IsSending);
        Assert.Equal("Sending 1 of 3…", rig.Session.RailLine);
        Assert.Equal("1 of 3 sent", rig.Session.Announcement);
        Assert.False(rig.Send.CanSend);

        // Another list cannot be opened under it, and the reason is on screen.
        Assert.False(rig.Model.CanSwitchList);
        await rig.Model.OpenPathAsync(Path.Combine(_folder, "other.db"), "Other");
        Assert.Equal(MainWindowViewModel.WaitForTheSend, rig.Model.ListStatus);
        Assert.False(File.Exists(Path.Combine(_folder, "other.db")));

        // Import waits too.
        await rig.Model.ShowImportAsync();
        Assert.IsType<PeopleViewModel>(rig.Model.Current);

        // Away and back: the same send, still running, and no second one.
        await rig.Model.ShowSendAsync();
        Assert.True(rig.Send.Sending);
        Assert.False(await rig.Session.SendAsync(new SendRequest("", "again", "x", [], null, null, false)));

        gate.SetResult();
        await running;
        Assert.Equal(3, rig.Email.Sent.Count);
        Assert.True(rig.Model.CanSwitchList);
    });

    [Fact]
    public Task Stopping_says_who_has_it_and_points_at_the_rest() => With(async rig =>
    {
        rig.Email.Before = n =>
        {
            if (n == 1) rig.Session.Stop();
            return Task.CompletedTask;
        };
        rig.Send.Body = "Practice is Friday.";

        await rig.Send.SendCommand.ExecuteAsync(null);

        Assert.Equal(SendEnd.Stopped, rig.Session.LastEnd);
        Assert.StartsWith("Stopped. 2 people have it; 1 hasn’t been sent anything.", rig.Session.ResultLine, StringComparison.Ordinal);
        Assert.Equal(Tone.Warn, rig.Session.ResultTone);

        // And Sent messages offers to finish it.
        await rig.Model.ShowHistoryAsync();
        var history = (HistoryViewModel)rig.Model.Current;
        Assert.True(history.IsStopped);
        Assert.Equal("Send to the rest", history.RetryLabel);
        Assert.True(history.CanRetry);
    });

    /// <summary>Once "Send to the rest" has reached them, the send that stopped has
    /// nobody left to offer — it once went on ticking all of them again.</summary>
    [Fact]
    public Task After_sending_to_the_rest_the_stopped_send_offers_nobody_again() => With(async rig =>
    {
        rig.Email.Before = n =>
        {
            if (n == 1) rig.Session.Stop();
            return Task.CompletedTask;
        };
        rig.Send.Subject = "Practice";
        rig.Send.Body = "Practice is Friday.";
        await rig.Send.SendCommand.ExecuteAsync(null);
        rig.Email.Before = null;
        var stopped = rig.Session.LastBatch!.Value;

        await rig.Model.ShowHistoryAsync();
        await ((HistoryViewModel)rig.Model.Current).TryAgainCommand.ExecuteAsync(null);
        Assert.Single(rig.Send.Rows, r => r.IsSelected);
        await rig.Send.SendCommand.ExecuteAsync(null);
        Assert.Equal(3, rig.Email.Sent.Count);

        await rig.Model.ShowHistoryAsync();
        var history = (HistoryViewModel)rig.Model.Current;
        await history.Batches.Single(r => r.Batch.Id == stopped).OpenCommand.ExecuteAsync(null);
        Assert.Equal("", history.RetryLabel);
        Assert.False(history.CanRetry);
    });

    /// <summary>Something breaking part way is said plainly, without the exception's
    /// words, and without the old promise that nothing would go out twice — pressing
    /// Send again would send it to everybody again.</summary>
    [Fact]
    public Task A_send_that_breaks_off_points_at_the_rest_and_shows_no_exception() => With(async rig =>
    {
        rig.Email.Before = n => n == 1
            ? throw new InvalidOperationException("socket 10054 at smtp.example.com for p1@example.com")
            : Task.CompletedTask;
        rig.Send.Body = "Practice is Friday.";

        await rig.Send.SendCommand.ExecuteAsync(null);

        Assert.Equal(SendEnd.BrokeOff, rig.Session.LastEnd);
        Assert.True(rig.Session.ResultIsCrit);
        Assert.StartsWith("The send stopped part way because something went wrong. 1 person has it.",
            rig.Session.ResultLine, StringComparison.Ordinal);
        Assert.Contains("Send to the rest", rig.Session.ResultLine, StringComparison.Ordinal);
        Assert.DoesNotContain("10054", rig.Session.ResultLine, StringComparison.Ordinal);
        Assert.DoesNotContain("will not go out twice", rig.Session.ResultLine, StringComparison.Ordinal);
    });

    [Fact]
    public Task Closing_in_the_middle_of_a_send_asks_first() => With(async rig =>
    {
        var gate = new TaskCompletionSource();
        rig.Email.Before = n => n == 1 ? gate.Task : Task.CompletedTask;
        rig.Send.Body = "Practice is Friday.";
        var running = rig.Send.SendCommand.ExecuteAsync(null);

        Assert.False(rig.Model.MayClose());
        Assert.True(rig.Model.AskingToClose);
        Assert.Equal("Yours Truly is still sending (1 of 3). If you close now, the other 2 won’t get it.",
            rig.Model.CloseQuestion);

        rig.Model.KeepSendingCommand.Execute(null);
        Assert.False(rig.Model.AskingToClose);
        Assert.True(rig.Session.IsSending);

        var closed = false;
        rig.Model.CloseNow += () => closed = true;
        Assert.False(rig.Model.MayClose());
        var stopping = rig.Model.StopAndCloseCommand.ExecuteAsync(null);
        gate.SetResult();
        await stopping;
        await running;

        Assert.True(closed);
        Assert.Equal(SendEnd.Stopped, rig.Session.LastEnd);
        Assert.True(rig.Model.MayClose());
    });

    /// <summary>An update restarts the app; it must wait for a send.</summary>
    [Fact]
    public Task An_update_waits_for_a_send()
    {
        var updater = new UpdateService(UpdateService.DefaultRepository);
        return With(async rig =>
        {
            var gate = new TaskCompletionSource();
            rig.Email.Before = n => n == 1 ? gate.Task : Task.CompletedTask;
            rig.Send.Body = "Practice is Friday.";

            Assert.False(updater.IsSending());
            var running = rig.Send.SendCommand.ExecuteAsync(null);
            Assert.True(updater.IsSending());
            gate.SetResult();
            await running;
            Assert.False(updater.IsSending());
        }, updates: updater);
    }

    [Fact]
    public Task More_than_ten_people_are_asked_about_first() => With(async rig =>
    {
        rig.Send.Subject = "Practice";
        rig.Send.Body = "Practice is Friday.";

        await rig.Send.SendCommand.ExecuteAsync(null);
        Assert.True(rig.Send.Confirming);
        Assert.Empty(rig.Email.Sent);
        Assert.Equal("Send this to 12 people?", rig.Send.ConfirmTitle);
        Assert.StartsWith("12 emails.", rig.Send.ConfirmDetail, StringComparison.Ordinal);
        Assert.False(rig.Send.ShowSendButton);

        rig.Send.GoBackCommand.Execute(null);
        Assert.False(rig.Send.Confirming);
        Assert.Empty(rig.Email.Sent);

        await rig.Send.SendCommand.ExecuteAsync(null);
        await rig.Send.ConfirmSendCommand.ExecuteAsync(null);
        Assert.Equal(12, rig.Email.Sent.Count);
    }, people: 12);

    [Fact]
    public Task Without_a_signature_nothing_goes_and_it_says_why() => With(async rig =>
    {
        rig.Send.Body = "Practice is Friday.";
        Assert.False(rig.Send.CanSend);
        Assert.Contains("Add a signature on the Setup screen first", rig.Send.WhyNotSending, StringComparison.Ordinal);
        await Task.CompletedTask;
    }, signed: false);

    [Fact]
    public Task A_channel_that_is_not_set_up_stops_the_send_before_it_starts() => With(async rig =>
    {
        rig.Send.Body = "Practice is Friday.";
        Assert.False(rig.Send.CanSend);
        Assert.Contains("Email isn’t set up yet, and 3 of these go by email.", rig.Send.WhyNotSending, StringComparison.Ordinal);
        Assert.Contains("Everyone by text", rig.Send.WhyNotSending, StringComparison.Ordinal);

        // The way out it suggests works.
        rig.Send.SendVia = SendVia.Text;
        Assert.True(rig.Send.CanSend);
        await Task.CompletedTask;
    }, emailSetUp: false);

    [Fact]
    public Task No_subject_on_emails_is_a_warning_beside_the_button() => With(async rig =>
    {
        rig.Send.Body = "Practice is Friday.";
        Assert.True(rig.Send.CanSend);
        Assert.Contains("3 emails will go out with no subject line", rig.Send.WarningLine, StringComparison.Ordinal);
        rig.Send.Subject = "Practice";
        Assert.False(rig.Send.HasWarning);
        await Task.CompletedTask;
    });

    /// <summary>Trying again is for the people the send missed, and nobody else.</summary>
    [Fact]
    public Task Trying_again_ticks_only_who_it_did_not_reach() => With(async rig =>
    {
        IReadOnlyList<Recipient> everyone;
        await using (var db = rig.Services.Db())
        {
            everyone = await new DirectoryService(db).RecipientsAsync();
            db.MessageBatches.Add(new YoursTruly.Data.Entities.MessageBatch
            {
                Subject = "Practice", Body = "Practice is Friday.\n— Jonathan Allen, Thunder FC",
                AudienceDescription = "Committee (3)", SentAt = DateTimeOffset.UtcNow,
                Deliveries =
                [
                    new() { PersonId = everyone[0].Id, Channel = Channel.Email, Address = "p0@example.com",
                            Status = YoursTruly.Data.Entities.DeliveryStatus.Sent },
                    new() { PersonId = everyone[1].Id, Channel = Channel.Email, Address = "p1@example.com",
                            Status = YoursTruly.Data.Entities.DeliveryStatus.Failed, Error = "Refused." },
                    new() { PersonId = everyone[2].Id, Channel = Channel.Email, Address = "p2@example.com",
                            Status = YoursTruly.Data.Entities.DeliveryStatus.Pending },
                ],
            });
            await db.SaveChangesAsync();
        }

        await rig.Model.ShowHistoryAsync();
        var history = (HistoryViewModel)rig.Model.Current;
        Assert.Equal("Try the 1 that didn’t go again", history.RetryLabel);
        await history.TryAgainCommand.ExecuteAsync(null);

        var send = rig.Send;
        Assert.Equal("Practice is Friday.", send.Body);
        Assert.Equal([everyone[1].Id], send.Rows.Where(r => r.IsSelected).Select(r => r.Id));
        Assert.StartsWith("Ticked the 1 person this didn’t reach", send.FollowUpLine, StringComparison.Ordinal);
        Assert.StartsWith("1 person may already have it", send.FollowUpMaybe, StringComparison.Ordinal);

        // "Send this to more people" is the other button: everybody without it, except
        // whoever may already have it.
        await rig.Model.ShowHistoryAsync();
        await ((HistoryViewModel)rig.Model.Current).SendToMoreCommand.ExecuteAsync(null);
        Assert.Equal(
            new[] { everyone[1].Id, everyone[3].Id }.Order(),
            rig.Send.Rows.Where(r => r.IsSelected).Select(r => r.Id).Order());
    }, people: 4);

    [Fact]
    public Task An_unsent_message_is_kept_for_the_list_and_forgotten_once_sent() => With(async rig =>
    {
        rig.Send.Subject = "Practice";
        rig.Send.Body = "Practice is Friday.";
        rig.Send.SendVia = SendVia.Text;

        var drafts = DraftStore.Beside(rig.Services.SettingsPath);
        var file = drafts.FileFor(rig.Services.DatabasePath!);
        Assert.True(File.Exists(file));
        Assert.DoesNotContain("contacts", Path.GetFileName(file), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.GetDirectoryName(rig.Services.SettingsPath), Path.GetDirectoryName(Path.GetDirectoryName(file)));

        // A screen built afresh — another window, a restart — finds it again.
        var again = new SendViewModel(rig.Services, rig.Store, session: rig.Session, drafts: drafts);
        await again.LoadAsync();
        Assert.Equal("Practice", again.Subject);
        Assert.Equal("Practice is Friday.", again.Body);
        Assert.Same(SendVia.Text, again.SendVia);

        await rig.Send.SendCommand.ExecuteAsync(null);
        Assert.Equal(SendEnd.Finished, rig.Session.LastEnd);
        Assert.False(File.Exists(file));
    });

    [Fact]
    public Task A_copy_goes_to_you_by_each_way_the_send_will_go_and_is_recorded_nowhere() => With(async rig =>
    {
        await using (var db = rig.Services.Db())
        {
            var first = (await new DirectoryService(db).RecipientsAsync())[0];
            await new DirectoryService(db).SetPreferredChannelsAsync(first.Id, ChannelSet.Of(Channel.Email, Channel.Text));
        }
        await rig.Model.ShowSendAsync();
        rig.Send.Subject = "Practice";
        rig.Send.Body = "Practice is Friday.";

        await rig.Send.SendMeACopyCommand.ExecuteAsync(null);

        Assert.Equal("me@example.com", Assert.Single(rig.Email.Sent).Address);
        Assert.Equal("+14355550199", Assert.Single(rig.Text.Sent).Address);
        Assert.Equal("A copy went to me@example.com by email. A copy went to (435) 555-0199 by text.", rig.Send.CopyLine);

        await using (var db = rig.Services.Db())
            Assert.Empty(await new MessageLogService(db).RecentAsync());
    });

    [Fact]
    public Task Nobody_reachable_after_an_import_can_be_given_a_way_in_one_go() => With(async rig =>
    {
        rig.Send.Body = "Practice is Friday.";
        Assert.Equal(0, rig.Send.WillReceive);
        Assert.True(rig.Send.AnyWithoutChannel);
        Assert.StartsWith("None of the 3 ticked people has a way to hear from you chosen yet.", rig.Send.WhyNotSending, StringComparison.Ordinal);

        await rig.Send.ChooseChannelsCommand.ExecuteAsync(ChannelRuleChoice.All[0]);
        Assert.Equal(3, rig.Send.WillReceive);
        Assert.Equal(3, rig.Send.EmailCount);
        Assert.Equal("Chose email for 3 people.", rig.Send.ChannelsLine);
        Assert.True(rig.Send.CanUndoChannels);

        await rig.Send.UndoChannelsCommand.ExecuteAsync(null);
        Assert.Equal(0, rig.Send.WillReceive);
        Assert.False(rig.Send.CanUndoChannels);
    }, channel: Channel.None);

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a temp folder left behind harms nothing */ }
    }
}
