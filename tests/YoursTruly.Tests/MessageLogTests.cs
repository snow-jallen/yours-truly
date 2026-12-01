using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Data.Entities;
using YoursTruly.Messaging;
using Microsoft.EntityFrameworkCore;

namespace YoursTruly.Tests;

public sealed class MessageLogTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"yourstruly-log-{Guid.NewGuid():N}.db");

    private sealed class FakeSender(Channel channel, SendOutcome? outcome = null) : IMessageSender
    {
        public Channel Channel { get; } = channel;
        public bool IsConfigured => true;

        public Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken ct) =>
            Task.FromResult(outcome ?? SendOutcome.Sent("ID1"));

        public Task<CredentialCheck> TestAsync(string address, CancellationToken ct) =>
            Task.FromResult(CredentialCheck.Working("fine"));
    }

    private AppDbContext Open()
    {
        var db = AppDatabase.Open(_path);
        db.Database.Migrate();
        return db;
    }

    private static async Task<Recipient> PersonAsync(
        AppDbContext db, string last, Channel channel, string? email = "a@example.com",
        string? phone = "+14355550100")
    {
        var person = new Person
        {
            LastName = last, FirstName = "Test", DisplayName = $"{last}, Test",
            PreferredChannels = ChannelSet.Of(channel),
            FirstSeenOn = new DateOnly(2026, 9, 16), LastSeenOn = new DateOnly(2026, 9, 16),
        };
        db.People.Add(person);
        await db.SaveChangesAsync();
        return new Recipient(person.Id, last, "Test", person.DisplayName, 40, 3, 4,
            ChannelSet.Of(channel), email, phone, true);
    }

    private static BroadcastService Broadcast(AppDbContext db, SendOutcome? outcome = null) =>
        new(db, new Dictionary<Channel, IMessageSender>
        {
            [Channel.Email] = new FakeSender(Channel.Email, outcome),
            [Channel.Text] = new FakeSender(Channel.Text, outcome),
        });

    [Fact]
    public async Task Every_send_is_listed_afterwards_with_what_it_said_and_who_it_went_to()
    {
        using var db = Open();
        var people = new[]
        {
            await PersonAsync(db, "Ashgrove", Channel.Email),
            await PersonAsync(db, "Quilley", Channel.Text),
        };

        await Broadcast(db).SendAsync("Stake dinner", "Friday at 6:30.", "Everyone active (2)", people);

        var log = new MessageLogService(db);
        var batch = Assert.Single(await log.RecentAsync());

        Assert.Equal("Stake dinner", batch.Headline);
        Assert.Equal("Everyone active (2)", batch.Audience);
        Assert.Equal(2, batch.Sent);
        Assert.Equal("2 sent", batch.Outcome);

        var deliveries = await log.DeliveriesAsync(batch.Id);
        Assert.Equal(["Ashgrove, Test", "Quilley, Test"], deliveries.Select(d => d.PersonName));
        Assert.Equal("Email", deliveries[0].ChannelLabel);
        Assert.Equal("(435) 555-0100", deliveries[1].AddressForDisplay);
        Assert.All(deliveries, d => Assert.True(d.Delivered));
    }

    [Fact]
    public async Task Somebody_already_has_a_message_once_any_one_copy_of_it_went_out()
    {
        using var db = Open();
        var received = await PersonAsync(db, "Ashgrove", Channel.Email);
        var oneOfTwo = (await PersonAsync(db, "Bellweather", Channel.Email)) with
        {
            PreferredChannels = ChannelSet.Of(Channel.Email, Channel.Text),
        };
        var failed = await PersonAsync(db, "Carrowmore", Channel.Text, phone: "+14355550199");
        var skipped = await PersonAsync(db, "Denholm", Channel.None, email: null, phone: null);

        // E-mail works and texts fail, so Bellweather's e-mail lands and her text does
        // not, and Carrowmore, text only, gets nothing at all.
        var service = new BroadcastService(db, new Dictionary<Channel, IMessageSender>
        {
            [Channel.Email] = new FakeSender(Channel.Email),
            [Channel.Text] = new FakeSender(Channel.Text, SendOutcome.Failed("The number is not in service.")),
        }, wait: (_, _) => Task.CompletedTask);
        var batch = await service.SendAsync("Dinner", "Friday.", "Everyone (4)", [received, oneOfTwo, failed, skipped]);

        var earlier = await new MessageLogService(db).EarlierSendAsync(batch.Id);

        Assert.NotNull(earlier);
        Assert.Equal("Dinner", earlier.Subject);
        Assert.Equal("Friday.", earlier.Body);
        Assert.Equal(new HashSet<Guid> { received.Id, oneOfTwo.Id }, earlier.AlreadyReceived);

        // Who a retry is for: the people this send was for and did not reach — and
        // nobody else on the list.
        Assert.Equal(new HashSet<Guid> { failed.Id, skipped.Id }, earlier.Missed);
        Assert.False(earlier.Interrupted);

        // Counted by person as well as by copy, for the result line and the history.
        var tally = await new MessageLogService(db).TallyAsync(batch.Id);
        Assert.Equal(new SendTally(MessagesSent: 2, PeopleReached: 2, People: 4, Failed: 2, LeftOut: 1, MaybeSent: 0), tally);

        var listed = Assert.Single(await new MessageLogService(db).RecentAsync());
        Assert.Equal(4, listed.People);
        Assert.Equal(2, listed.PeopleReached);
        Assert.Equal(2, listed.PeopleMissed);
        Assert.Equal("Try the 2 that didn’t go again", listed.RetryLabel);
        Assert.True(listed.AnyTrouble);
    }

    [Fact]
    public async Task A_send_that_stopped_part_way_says_how_far_it_got_and_offers_the_rest()
    {
        using var db = Open();
        var people = new[]
        {
            await PersonAsync(db, "Ashgrove", Channel.Email),
            await PersonAsync(db, "Bellweather", Channel.Email),
            await PersonAsync(db, "Carrowmore", Channel.Email),
        };

        using var stop = new CancellationTokenSource();
        var progress = new SynchronousProgress(p => { if (p.Done == 1) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Broadcast(db).SendAsync("Dinner", "Friday.", "Everyone (3)", people, progress, cancellation: stop.Token));

        var listed = Assert.Single(await new MessageLogService(db).RecentAsync());
        Assert.True(listed.Interrupted);
        Assert.Equal("Stopped part way — 1 of 3 sent", listed.Outcome);
        Assert.Equal("Send to the rest", listed.RetryLabel);

        var earlier = await new MessageLogService(db).EarlierSendAsync(listed.Id);
        Assert.True(earlier!.Interrupted);
        Assert.Equal(new HashSet<Guid> { people[1].Id, people[2].Id }, earlier.Missed);
    }

    [Fact]
    public async Task Once_the_rest_have_been_sent_to_the_stopped_send_offers_nobody_again()
    {
        using var db = Open();
        var people = new[]
        {
            await PersonAsync(db, "Ashgrove", Channel.Email),
            await PersonAsync(db, "Bellweather", Channel.Email),
            await PersonAsync(db, "Carrowmore", Channel.Email),
        };

        using var stop = new CancellationTokenSource();
        var progress = new SynchronousProgress(p => { if (p.Done == 1) stop.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Broadcast(db).SendAsync("Dinner", "Friday.", "Everyone (3)", people, progress, cancellation: stop.Token));
        var log = new MessageLogService(db);
        var stopped = Assert.Single(await log.RecentAsync()).Id;

        // "Send to the rest": a second send, of the same message, to the two it missed.
        var rest = await Broadcast(db).SendAsync("Dinner", "Friday.", "The rest (2)", [people[1], people[2]], follows: stopped);

        var listed = await log.RecentAsync();
        var first = listed.Single(b => b.Id == stopped);
        Assert.Equal(0, first.PeopleMissed);
        Assert.Equal("", first.RetryLabel);
        Assert.Equal(0, listed.Single(b => b.Id == rest.Id).PeopleMissed);

        var again = await log.EarlierSendAsync(stopped);
        Assert.Empty(again!.Missed);
        Assert.Equal(people.Select(p => p.Id).ToHashSet(), again.AlreadyReceived);

        // And from the second send, the first one's people already have it too.
        Assert.Equal(people.Select(p => p.Id).ToHashSet(), (await log.EarlierSendAsync(rest.Id))!.AlreadyReceived);
    }

    [Fact]
    public async Task A_retry_of_a_retry_still_counts_the_whole_chain()
    {
        using var db = Open();
        var people = new[]
        {
            await PersonAsync(db, "Ashgrove", Channel.Email),
            await PersonAsync(db, "Bellweather", Channel.Text),
            await PersonAsync(db, "Carrowmore", Channel.Text),
        };

        // Nothing goes the first time round. Then Bellweather is tried again on her own,
        var first = await Broadcast(db, SendOutcome.Failed("The number is not in service.")).SendAsync(
            "", "Friday.", "Everyone (3)", people);
        var second = await Broadcast(db).SendAsync("", "Friday.", "Again (1)", [people[1]], follows: first.Id);
        // and Carrowmore from the second send's record. Only Ashgrove is still missed.
        await Broadcast(db).SendAsync("", "Friday.", "Again (1)", [people[2]], follows: second.Id);

        var log = new MessageLogService(db);
        var earlier = await log.EarlierSendAsync(first.Id);
        Assert.Equal(new HashSet<Guid> { people[0].Id }, earlier!.Missed);
        Assert.Equal(1, (await log.RecentAsync()).Single(b => b.Id == first.Id).PeopleMissed);
    }

    [Fact]
    public async Task A_different_message_does_not_join_the_chain()
    {
        using var db = Open();
        var person = await PersonAsync(db, "Ashgrove", Channel.Email);
        var failed = await Broadcast(db, SendOutcome.Failed("Gmail needs an app password.")).SendAsync(
            "Dinner", "Friday.", "Everyone (1)", [person]);

        await Broadcast(db).SendAsync("Picnic", "Saturday.", "Everyone (1)", [person]);

        var listed = (await new MessageLogService(db).RecentAsync()).Single(b => b.Id == failed.Id);
        Assert.Equal(1, listed.PeopleMissed);
    }

    /// <summary>The screen draws one result per row from these flags. A failed row once
    /// drew two, one on top of the other.</summary>
    [Theory]
    [InlineData(DeliveryStatus.Sent, "Sent")]
    [InlineData(DeliveryStatus.Failed, "Failed")]
    [InlineData(DeliveryStatus.Skipped, "Skipped")]
    [InlineData(DeliveryStatus.Pending, "May have been sent")]
    public void Every_delivery_shows_exactly_one_result(DeliveryStatus status, string label)
    {
        var delivery = new SentDelivery(Guid.NewGuid(), "Ashgrove, Test", Channel.Email, "a@example.com", status, null, null);
        var shown = new[] { delivery.Delivered, delivery.Wrong, delivery.NotSent, delivery.Unsure };
        Assert.Single(shown, on => on);
        Assert.Equal(label, delivery.StatusLabel);
    }

    /// <summary>Progress&lt;T&gt; posts to a context; this reports on the spot, so a
    /// test can stop a send at an exact point.</summary>
    private sealed class SynchronousProgress(Action<BroadcastProgress> report) : IProgress<BroadcastProgress>
    {
        public void Report(BroadcastProgress value) => report(value);
    }

    [Fact]
    public async Task Another_send_does_not_count_towards_who_already_has_this_one()
    {
        using var db = Open();
        var first = await PersonAsync(db, "Ashgrove", Channel.Email);
        var second = await PersonAsync(db, "Bellweather", Channel.Email);

        var dinner = await Broadcast(db).SendAsync("Dinner", "Friday.", "Everyone (1)", [first]);
        await Broadcast(db).SendAsync("Picnic", "Saturday.", "Everyone (1)", [second]);

        var earlier = await new MessageLogService(db).EarlierSendAsync(dinner.Id);
        Assert.Equal([first.Id], earlier!.AlreadyReceived);
        Assert.Null(await new MessageLogService(db).EarlierSendAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_message_with_no_subject_is_listed_by_its_first_line()
    {
        using var db = Open();
        await Broadcast(db).SendAsync("", "Dinner has moved to Thursday.\nSame time.", "Everyone (1)",
            [await PersonAsync(db, "Ashgrove", Channel.Email)]);

        Assert.Equal("Dinner has moved to Thursday.", (await new MessageLogService(db).RecentAsync())[0].Headline);
    }

    [Fact]
    public async Task What_went_wrong_is_kept_in_the_words_the_user_was_shown()
    {
        using var db = Open();
        var failing = Broadcast(db, SendOutcome.Failed("Gmail needs an app password."));

        await failing.SendAsync("Dinner", "Friday.", "Everyone (1)",
            [await PersonAsync(db, "Ashgrove", Channel.Email)]);

        var log = new MessageLogService(db);
        var batch = (await log.RecentAsync())[0];
        Assert.Equal("0 sent, 1 failed, 0 skipped", batch.Outcome);

        var delivery = Assert.Single(await log.DeliveriesAsync(batch.Id));
        Assert.True(delivery.Wrong);
        Assert.Equal("Gmail needs an app password.", delivery.Error);
    }

    [Fact]
    public async Task Somebody_who_could_not_be_reached_is_recorded_as_skipped_not_sent()
    {
        using var db = Open();
        await Broadcast(db).SendAsync("Dinner", "Friday.", "Everyone (1)",
            [await PersonAsync(db, "Yardley", Channel.None, email: null, phone: null)]);

        var log = new MessageLogService(db);
        var delivery = Assert.Single(await log.DeliveriesAsync((await log.RecentAsync())[0].Id));

        Assert.Equal("Skipped", delivery.StatusLabel);
        Assert.False(delivery.Delivered);
        Assert.Contains("Nobody has chosen", delivery.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_person_s_whole_history_can_be_read_back_newest_first()
    {
        using var db = Open();
        var person = await PersonAsync(db, "Ashgrove", Channel.Email);

        await Broadcast(db).SendAsync("First", "One.", "Everyone (1)", [person]);
        await Broadcast(db).SendAsync("Second", "Two.", "Everyone (1)", [person]);

        var history = await new MessageLogService(db).ForPersonAsync(person.Id);

        Assert.Equal(2, history.Count);
        Assert.All(history, d => Assert.Equal("Ashgrove, Test", d.PersonName));
    }

    [Fact]
    public async Task Newest_sends_are_listed_first()
    {
        using var db = Open();
        var person = await PersonAsync(db, "Ashgrove", Channel.Email);

        await Broadcast(db).SendAsync("Older", "One.", "Everyone (1)", [person]);
        await Broadcast(db).SendAsync("Newer", "Two.", "Everyone (1)", [person]);

        Assert.Equal(["Newer", "Older"], (await new MessageLogService(db).RecentAsync()).Select(b => b.Headline));
    }

    [Fact]
    public async Task The_record_of_a_send_can_be_copied_out_as_text()
    {
        using var db = Open();
        await Broadcast(db).SendAsync("Stake dinner", "Friday at 6:30.", "Alder 2nd Ward (1)",
            [await PersonAsync(db, "Ashgrove", Channel.Email)]);

        var log = new MessageLogService(db);
        var text = await log.AsTextAsync((await log.RecentAsync())[0].Id);

        Assert.Contains("Alder 2nd Ward (1)", text, StringComparison.Ordinal);
        Assert.Contains("Friday at 6:30.", text, StringComparison.Ordinal);
        Assert.Contains("Ashgrove, Test", text, StringComparison.Ordinal);
        Assert.Contains("Sent", text, StringComparison.Ordinal);
    }

    /// <summary>The whole point of the redaction: a log a user sends to somebody helping
    /// them must not be a copy of the directory.</summary>
    [Fact]
    public async Task Nothing_identifying_reaches_the_log_when_a_send_goes_wrong()
    {
        var folder = Path.Combine(Path.GetTempPath(), $"yourstruly-privacy-{Guid.NewGuid():N}");
        try
        {
            var log = new YoursTruly.App.JsonlActivityLog(folder);
            using var _ = YoursTruly.Core.Diagnostics.Log.Use(log);

            using var db = Open();
            var person = await PersonAsync(db, "Ashgrove", Channel.Email, email: "adelaide@example.com");

            await Broadcast(db, SendOutcome.Failed("Gmail would not deliver to adelaide@example.com."))
                .SendAsync("Stake dinner", "Dinner is Friday at 6:30.", "Alder 2nd Ward (1)", [person]);

            var written = await File.ReadAllTextAsync(log.TodaysFile);

            Assert.Contains("delivery.problem", written, StringComparison.Ordinal);
            Assert.DoesNotContain("adelaide@example.com", written, StringComparison.Ordinal);
            Assert.DoesNotContain("Ashgrove", written, StringComparison.Ordinal);
            Assert.DoesNotContain("Dinner is Friday", written, StringComparison.Ordinal);
        }
        finally
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
            catch (IOException) { }
        }
    }

    public void Dispose()
    {
        try { if (File.Exists(_path)) File.Delete(_path); }
        catch (IOException) { }
    }
}
