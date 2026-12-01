using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data.Entities;
using YoursTruly.Messaging;
using Microsoft.EntityFrameworkCore;

namespace YoursTruly.Data;

/// <summary>How far a send has got. <see cref="NextTextIn"/> is set while it is
/// waiting before the next text, so the screen can say why nothing is happening.</summary>
public sealed record BroadcastProgress(int Done, int Total, string Who, TimeSpan? NextTextIn = null);

/// <summary>A channel some of a send needs that cannot send yet, and how many messages
/// would go that way. <see cref="Message"/> is for the screen, to say before anything
/// is sent rather than three hundred times after.</summary>
public sealed record UnconfiguredChannel(Channel Channel, int Messages)
{
    public string Message =>
        $"{Name} isn’t set up yet, and {Messages} of these {(Messages == 1 ? "message goes" : "messages go")} " +
        $"{Way}. Set it up in Setup, or leave those people out.";

    private string Name => Channel switch
    {
        Channel.Email => "Email",
        Channel.Text => "Texting",
        Channel.Voice => "Calling",
        _ => Channel.ToWire(),
    };

    private string Way => Channel switch
    {
        Channel.Email => "by email",
        Channel.Text => "by text",
        Channel.Voice => "by phone call",
        _ => "that way",
    };
}

/// <summary>Sends one message to a chosen set of people and writes down what happened
/// to each of them, on each channel they asked for.
///
/// Texts are spaced out by <see cref="TextPacing"/> when <paramref name="paceTexts"/>
/// says so; e-mails and calls never are. The caller decides, because the reason for the
/// gaps is the route rather than the channel — see TextTransports.NeedsPacing. It
/// defaults to true so that a caller who forgets errs towards protecting a real phone
/// number rather than towards hammering it.
///
/// <paramref name="wait"/> and <paramref name="random"/> exist for the tests, which
/// should neither sleep nor depend on luck.</summary>
public sealed class BroadcastService(
    AppDbContext db,
    IReadOnlyDictionary<Channel, IMessageSender> senders,
    Func<TimeSpan, CancellationToken, Task>? wait = null,
    Random? random = null,
    bool paceTexts = true)
{
    private readonly Func<TimeSpan, CancellationToken, Task> _wait = wait ?? Task.Delay;
    private readonly Random _random = random ?? Random.Shared;

    /// <summary>Which channels this send would use that cannot send: no sender for
    /// them, or one whose settings are missing. Counted in messages, since that is what
    /// would fail. Only people who could otherwise be reached count — somebody with no
    /// e-mail address is skipped whether or not e-mail is set up.</summary>
    public IReadOnlyList<UnconfiguredChannel> NotSetUp(IReadOnlyList<Recipient> chosen, Channel? via = null) =>
        NotSetUp(senders, chosen, via);

    /// <summary>The same question asked before there is a database to send into — the
    /// Send screen asks it on every change of who is ticked, to say so beside the button.</summary>
    public static IReadOnlyList<UnconfiguredChannel> NotSetUp(
        IReadOnlyDictionary<Channel, IMessageSender> senders, IReadOnlyList<Recipient> chosen, Channel? via = null) =>
        [.. chosen
            .SelectMany(person => Reaches(person, via))
            .Where(reach => reach.CanReceive && !CanSendBy(senders, reach.Channel))
            .GroupBy(reach => reach.Channel)
            .OrderBy(g => g.Key)
            .Select(g => new UnconfiguredChannel(g.Key, g.Count()))];

    private static bool CanSendBy(IReadOnlyDictionary<Channel, IMessageSender> senders, Channel channel) =>
        senders.TryGetValue(channel, out var sender) && sender.IsConfigured;

    private static IReadOnlyList<Reachability> Reaches(Recipient person, Channel? via) =>
        via is { } channel ? [person.ReachabilityVia(channel)] : person.Reachabilities;

    /// <summary>Sends, recording every delivery as it goes.
    ///
    /// The batch is written first, and each delivery is written as pending before it
    /// is handed to the sender and updated as soon as the sender answers. So whatever
    /// stops a send — the user, a crash, the lid closing — the record is honest: a
    /// message that had gone is marked sent, one that was with the provider at the
    /// moment it stopped is still pending, which the history shows as "may have been
    /// sent", and everybody not yet reached is marked as not sent. A batch with no
    /// <see cref="MessageBatch.SentAt"/> is one that did not finish.
    ///
    /// When a channel fails in a way that will fail for everyone — a wrong password,
    /// an account at its daily limit (<see cref="SendOutcome.StopsRoute"/>) — or was
    /// never set up, the rest of that channel is marked as not sent with one reason,
    /// without trying or waiting, and the other channels carry on.
    ///
    /// <paramref name="follows"/> is the earlier send of this same message that this one
    /// finishes, so who has it is counted across both.</summary>
    public async Task<MessageBatch> SendAsync(
        string subject,
        string body,
        string audienceDescription,
        IReadOnlyList<Recipient> chosen,
        IProgress<BroadcastProgress>? progress = null,
        Channel? via = null,
        string? voiceRecordingUrl = null,
        bool speakAloud = false,
        Guid? follows = null,
        CancellationToken cancellation = default)
    {
        // The first send of the chain, so a retry of a retry still points at the start.
        Guid? root = null;
        if (follows is { } earlier)
            root = await db.MessageBatches.Where(b => b.Id == earlier)
                .Select(b => (Guid?)(b.FollowsBatchId ?? b.Id))
                .FirstOrDefaultAsync(cancellation);

        var batch = new MessageBatch
        {
            Subject = string.IsNullOrWhiteSpace(subject) ? null : subject,
            Body = body,
            VoiceRecordingPath = voiceRecordingUrl,
            AudienceDescription = audienceDescription,
            FollowsBatchId = root,
        };
        db.MessageBatches.Add(batch);
        await db.SaveChangesAsync(cancellation);

        // Channels that will not work for anybody, and the one reason given for each.
        var stopped = new Dictionary<Channel, string>();
        foreach (var (channel, sender) in senders)
            if (!sender.IsConfigured) stopped[channel] = NotSetUpReason(channel);

        var done = 0;
        var textedAlready = false;
        var recorded = new HashSet<(Guid, Channel)>();
        var message = new OutgoingMessage(subject, body, voiceRecordingUrl, speakAloud);

        try
        {
            foreach (var person in chosen)
            {
                cancellation.ThrowIfCancellationRequested();

                // Everything this person ticked, and all of it happens: somebody who asked
                // for a text and an e-mail gets both, as two deliveries with two records.
                foreach (var reach in Reaches(person, via))
                {
                    var delivery = new MessageDelivery
                    {
                        MessageBatchId = batch.Id,
                        PersonId = person.Id,
                        Channel = reach.Channel,
                        Address = reach.Address ?? "",
                    };

                    if (!reach.CanReceive)
                    {
                        delivery.Status = DeliveryStatus.Skipped;
                        delivery.Error = Explain(reach.Reason);
                    }
                    else if (!senders.TryGetValue(reach.Channel, out var sender))
                    {
                        delivery.Status = DeliveryStatus.Skipped;
                        delivery.Error = $"Yours Truly cannot send by {reach.Channel.ToWire()} yet.";
                    }
                    else if (stopped.TryGetValue(reach.Channel, out var reason))
                    {
                        delivery.Status = DeliveryStatus.Skipped;
                        delivery.Error = reason;
                    }
                    else
                    {
                        // Only between texts that actually go to the provider: a skipped
                        // person sends nothing, so there is nothing to space out from.
                        if (reach.Channel is Channel.Text && paceTexts)
                        {
                            if (textedAlready)
                            {
                                var gap = TextPacing.NextGap(_random);
                                progress?.Report(new BroadcastProgress(done, chosen.Count, person.FullName, gap));
                                await _wait(gap, cancellation);
                            }
                            textedAlready = true;
                        }

                        // Checked here rather than passed to the save of the pending row:
                        // a save cancelled half way would leave the row added but not
                        // written, to be written later as if it had been tried.
                        cancellation.ThrowIfCancellationRequested();
                        recorded.Add((person.Id, reach.Channel));
                        await SendOneAsync(sender, reach, delivery, message, stopped, cancellation);
                        continue;
                    }

                    Note(delivery);
                    db.MessageDeliveries.Add(delivery);
                    await db.SaveChangesAsync(CancellationToken.None);
                    recorded.Add((person.Id, reach.Channel));
                }

                progress?.Report(new BroadcastProgress(++done, chosen.Count, person.FullName));
            }
        }
        catch (Exception)
        {
            // Stopped by the user, or by something going wrong: either way, the people
            // not yet reached are written down as not sent before the send gives up.
            try { await RecordNotReachedAsync(batch, chosen, via, recorded); }
            catch (Exception e) { Log.Failure("send.record-rest", e); }
            Log.Record("send.stopped", Log.Details(("batch", batch.Id), ("done", done), ("of", chosen.Count)));
            throw;
        }

        batch.SentAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        return batch;
    }

    /// <summary>One message to one address: written down as pending, handed over, and
    /// written down again with what came back.
    ///
    /// The second write is not cancellable. Once the sender has answered, the message
    /// has either gone or not, and stopping the send must not lose the record of which.</summary>
    private async Task SendOneAsync(
        IMessageSender sender, Reachability reach, MessageDelivery delivery, OutgoingMessage message,
        Dictionary<Channel, string> stopped, CancellationToken cancellation)
    {
        delivery.Status = DeliveryStatus.Pending;
        db.MessageDeliveries.Add(delivery);
        await db.SaveChangesAsync(CancellationToken.None);

        SendOutcome outcome;
        try
        {
            outcome = await sender.SendAsync(reach.Address!, message, cancellation);
        }
        catch (Exception e)
        {
            // Nobody knows whether it went: the provider may have taken it a moment
            // before the connection dropped. Pending is the honest answer.
            delivery.Error = e is OperationCanceledException && cancellation.IsCancellationRequested
                ? "The send was stopped while this one was being sent, so it may or may not have gone."
                : "Something went wrong while this one was being sent, so it may or may not have gone.";
            await db.SaveChangesAsync(CancellationToken.None);
            if (e is not OperationCanceledException) Log.Failure("delivery.unknown", e, Log.Details(
                ("channel", delivery.Channel.ToWire()), ("address", Redact.Address(delivery.Address))));
            throw;
        }

        delivery.Status = outcome.Status switch
        {
            SendStatus.Sent => DeliveryStatus.Sent,
            SendStatus.Skipped => DeliveryStatus.Skipped,
            // The sender lost track of it after handing it over. Pending is what the
            // history shows as "may have been sent", and what "Try again" leaves alone.
            SendStatus.Unknown => DeliveryStatus.Pending,
            _ => DeliveryStatus.Failed,
        };
        delivery.ProviderMessageId = outcome.ProviderMessageId;
        delivery.Error = outcome.Error;
        delivery.CostMicros = outcome.CostMicros;
        if (outcome.Status == SendStatus.Sent) delivery.SentAt = DateTimeOffset.UtcNow;

        if (outcome.StopsRoute && outcome.Status != SendStatus.Sent)
        {
            stopped[delivery.Channel] =
                $"Not sent: {Doing(delivery.Channel)} stopped working part way through. {outcome.Error}";
            Log.Record("send.route-stopped", Log.Details(
                ("channel", delivery.Channel.ToWire()), ("reason", Redact.Failure(outcome.Error))));
        }

        Note(delivery);
        await db.SaveChangesAsync(CancellationToken.None);
    }

    /// <summary>Everyone a stopped send had not got to yet, marked as not sent, so the
    /// history lists them rather than leaving them out — and a follow-up includes them.</summary>
    private async Task RecordNotReachedAsync(
        MessageBatch batch, IReadOnlyList<Recipient> chosen, Channel? via, HashSet<(Guid, Channel)> recorded)
    {
        foreach (var person in chosen)
        foreach (var reach in Reaches(person, via))
        {
            if (!recorded.Add((person.Id, reach.Channel))) continue;
            db.MessageDeliveries.Add(new MessageDelivery
            {
                MessageBatchId = batch.Id,
                PersonId = person.Id,
                Channel = reach.Channel,
                Address = reach.Address ?? "",
                Status = DeliveryStatus.Skipped,
                Error = "Not sent: the send was stopped before it got to them.",
            });
        }

        // A delivery left Pending by a sender that was interrupted is already tracked
        // and saved; this saves the rest. Not cancellable, for the same reason.
        await db.SaveChangesAsync(CancellationToken.None);
    }

    private static void Note(MessageDelivery delivery)
    {
        if (delivery.Status is DeliveryStatus.Sent) return;
        Log.Record("delivery.problem", Log.Details(
            ("person", delivery.PersonId), ("channel", delivery.Channel.ToWire()),
            ("address", Redact.Address(delivery.Address)),
            ("status", delivery.Status.ToString()),
            ("reason", Redact.Failure(delivery.Error))));
    }

    private static string NotSetUpReason(Channel channel) =>
        $"Not sent: {Doing(channel)} is not set up yet. Set it up in Setup, then send to these people again.";

    private static string Doing(Channel channel) => channel switch
    {
        Channel.Email => "sending email",
        Channel.Text => "sending texts",
        Channel.Voice => "making phone calls",
        _ => $"sending by {channel.ToWire()}",
    };

    private static string Explain(UnreachableReason reason) => Unreachable.Sentence(reason);
}
