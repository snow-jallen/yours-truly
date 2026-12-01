using YoursTruly.Core.Domain;
using YoursTruly.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace YoursTruly.Data;

/// <summary>One message that was sent, as the history screen lists it.</summary>
public sealed record SentBatch(
    Guid Id,
    DateTimeOffset At,
    string? Subject,
    string Body,
    string Audience,
    int Sent,
    int Failed,
    int Skipped)
{
    /// <summary>Messages nobody knows went or not: with the sender when the send
    /// stopped, or handed over and never answered for. Shown as "may have been sent", never as either.</summary>
    public int MaybeSent { get; init; }

    /// <summary>The send did not finish: the app was closed, it crashed, or the user
    /// stopped it. Everything it did get to is still on record.</summary>
    public bool Interrupted { get; init; }

    public int Total => Sent + Failed + Skipped + MaybeSent;

    /// <summary>Everybody this send was for, counted once however many copies each had.</summary>
    public int People { get; init; }

    /// <summary>People at least one of whose copies went.</summary>
    public int PeopleReached { get; init; }

    /// <summary>People none of whose copies went and none of whose was in flight when
    /// it stopped — who "Try again" and "Send to the rest" are for. Counted across every
    /// send of this same message, so once a later one reaches them they are not missed.</summary>
    public int PeopleMissed { get; init; }

    /// <summary>Somebody did not get it, or it did not finish: the row is amber.</summary>
    public bool AnyTrouble => Failed > 0 || Skipped > 0 || MaybeSent > 0 || Interrupted;

    /// <summary>"16 Sep 2026, 6:42 PM", in the reader's own time zone.</summary>
    public string When => At.ToLocalTime().ToString("d MMM yyyy, h:mm tt");

    public string Headline => string.IsNullOrWhiteSpace(Subject) ? FirstLine : Subject!;

    private string FirstLine
    {
        get
        {
            var line = Body.Split('\n')[0].Trim();
            return line.Length <= 80 ? line : line[..80].TrimEnd() + "…";
        }
    }

    public string Outcome =>
        Interrupted
            ? $"Stopped part way — {PeopleReached} of {People} sent"
              + (MaybeSent > 0 ? $", {MaybeSent} may have been sent" : "")
            : (Failed == 0 && Skipped == 0 ? $"{Sent} sent" : $"{Sent} sent, {Failed} failed, {Skipped} skipped")
              + (MaybeSent > 0 ? $", {MaybeSent} may have been sent" : "");

    /// <summary>What the button that finishes this send says: "Send to the rest" for
    /// one that stopped, "Try the 5 that didn't go again" for one that finished with
    /// gaps. Empty when there is nobody to try again.</summary>
    public string RetryLabel =>
        PeopleMissed == 0 ? ""
        : Interrupted ? "Send to the rest"
        : PeopleMissed == 1 ? "Try the 1 that didn’t go again"
        : $"Try the {PeopleMissed} that didn’t go again";

    /// <summary>The tally the Send screen describes a finished send from.</summary>
    public SendTally Tally => new(Sent, PeopleReached, People, Failed, PeopleMissed, MaybeSent);
}

/// <summary>One person's copy of a message, and what became of it.</summary>
public sealed record SentDelivery(
    Guid PersonId,
    string PersonName,
    Channel Channel,
    string Address,
    DeliveryStatus Status,
    DateTimeOffset? At,
    string? Error)
{
    public string ChannelLabel => Channel switch
    {
        Channel.Email => "Email",
        Channel.Text => "Text",
        Channel.Voice => "Phone call",
        _ => "—",
    };

    public string AddressForDisplay =>
        Channel is Channel.Email ? Address : PhoneFormat.ForDisplay(Address);

    public string StatusLabel => Status switch
    {
        DeliveryStatus.Sent => "Sent",
        DeliveryStatus.Failed => "Failed",
        DeliveryStatus.Skipped => "Skipped",
        _ => "May have been sent",
    };

    /// <summary>Handed to the sender and never answered for: the send stopped while it
    /// was in flight, or the sender lost track of it. It may have gone; it may not.</summary>
    public bool MaybeSent => Status == DeliveryStatus.Pending;

    public string When => At is { } at ? at.ToLocalTime().ToString("h:mm tt") : "—";

    // Exactly one of these four is true for any delivery, so the screen draws exactly
    // one result: it once drew "Failed" and "Failed" again in grey on top of it.
    public bool Delivered => Status == DeliveryStatus.Sent;
    public bool Wrong => Status is DeliveryStatus.Failed;
    public bool NotSent => Status is DeliveryStatus.Skipped;
    public bool Unsure => !Delivered && !Wrong && !NotSent;
}

/// <summary>A message already sent, as the starting point for sending it to more
/// people: what it said, and who already has it.</summary>
public sealed record EarlierSend(
    Guid Id,
    DateTimeOffset At,
    string? Subject,
    string Body,
    IReadOnlySet<Guid> AlreadyReceived)
{
    /// <summary>People none of whose copies is known to have gone, but at least one of
    /// whose was with the sender when an earlier send stopped. They may have it. Not in
    /// <see cref="AlreadyReceived"/>, so the screen has to decide — and say — whether
    /// to send to them again.</summary>
    public IReadOnlySet<Guid> MaybeReceived { get; init; } = new HashSet<Guid>();

    /// <summary>People the send was for and did not reach: every copy failed, was not
    /// sent, or was never got to. Who "Try again" ticks — and nobody else, so retrying a
    /// send to one group stays a send to that group.</summary>
    public IReadOnlySet<Guid> Missed { get; init; } = new HashSet<Guid>();

    /// <summary>The send did not finish.</summary>
    public bool Interrupted { get; init; }
}

/// <summary>What was sent, when, and to whom. Written as each message goes out; this
/// only reads it back.</summary>
public sealed class MessageLogService(AppDbContext db)
{
    public Task<List<SentBatch>> RecentAsync(int take = 200, CancellationToken cancellation = default) =>
        db.MessageBatches
            .OrderByDescending(b => b.SentAt ?? b.CreatedAt)
            .Take(take)
            .Select(b => new SentBatch(
                b.Id,
                b.SentAt ?? b.CreatedAt,
                b.Subject,
                b.Body,
                b.AudienceDescription,
                b.Deliveries.Count(d => d.Status == DeliveryStatus.Sent),
                b.Deliveries.Count(d => d.Status == DeliveryStatus.Failed),
                b.Deliveries.Count(d => d.Status == DeliveryStatus.Skipped))
            {
                MaybeSent = b.Deliveries.Count(d => d.Status == DeliveryStatus.Pending),
                Interrupted = b.SentAt == null,
                People = b.Deliveries.Select(d => d.PersonId).Distinct().Count(),
                PeopleReached = b.Deliveries.Where(d => d.Status == DeliveryStatus.Sent)
                    .Select(d => d.PersonId).Distinct().Count(),
                // Across every send of this message, so once "Send to the rest" has
                // reached them this one stops offering them again.
                PeopleMissed = b.Deliveries
                    .Where(d => !db.MessageDeliveries.Any(o => o.PersonId == d.PersonId
                        && (o.MessageBatchId == (b.FollowsBatchId ?? b.Id)
                            || o.MessageBatch!.FollowsBatchId == (b.FollowsBatchId ?? b.Id))
                        && (o.Status == DeliveryStatus.Sent || o.Status == DeliveryStatus.Pending)))
                    .Select(d => d.PersonId).Distinct().Count(),
            })
            .AsNoTracking()
            .ToListAsync(cancellation);

    public Task<List<SentDelivery>> DeliveriesAsync(Guid batchId, CancellationToken cancellation = default) =>
        db.MessageDeliveries
            .Where(d => d.MessageBatchId == batchId)
            .OrderBy(d => d.Person!.LastName).ThenBy(d => d.Person!.FirstName)
            .Select(d => new SentDelivery(
                d.PersonId, d.Person!.DisplayName,
                d.Channel, d.Address, d.Status, d.SentAt, d.Error))
            .AsNoTracking()
            .ToListAsync(cancellation);

    /// <summary>Everything ever sent to one person, newest first — the answer to "when
    /// did I last reach them, and did it work?"</summary>
    public Task<List<SentDelivery>> ForPersonAsync(Guid personId, CancellationToken cancellation = default) =>
        db.MessageDeliveries
            .Where(d => d.PersonId == personId)
            .OrderByDescending(d => d.SentAt ?? d.MessageBatch!.CreatedAt)
            .Select(d => new SentDelivery(
                d.PersonId, d.Person!.DisplayName,
                d.Channel, d.Address, d.Status, d.SentAt, d.Error))
            .AsNoTracking()
            .ToListAsync(cancellation);

    /// <summary>One earlier send, with everyone who already received it.
    ///
    /// "Received" means at least one copy went out: a delivery marked
    /// <see cref="DeliveryStatus.Sent"/> on any channel. Somebody whose e-mail failed
    /// but whose text went has the message, so sending again would tell them twice.
    /// Somebody whose every copy failed, was skipped, or never got past pending does
    /// not have it, and is exactly who a second send is for.
    ///
    /// Pending is different since deliveries have been written down before being
    /// attempted: it means the message was with the sender when the send stopped. Those
    /// people are in <see cref="EarlierSend.MaybeReceived"/> instead.
    ///
    /// Both are counted across every send of this same message — the first, and each
    /// "Try again" or "Send to the rest" that followed it — so a retry of a send whose
    /// rest have since been sent to does not tick them all again.</summary>
    public async Task<EarlierSend?> EarlierSendAsync(Guid batchId, CancellationToken cancellation = default)
    {
        var batch = await db.MessageBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == batchId, cancellation);
        if (batch is null) return null;

        var root = batch.FollowsBatchId ?? batch.Id;
        var chain = db.MessageDeliveries
            .Where(d => d.MessageBatchId == root || d.MessageBatch!.FollowsBatchId == root);

        var received = await chain
            .Where(d => d.Status == DeliveryStatus.Sent)
            .Select(d => d.PersonId)
            .Distinct()
            .ToListAsync(cancellation);

        var maybe = await chain
            .Where(d => d.Status == DeliveryStatus.Pending)
            .Select(d => d.PersonId)
            .Distinct()
            .ToListAsync(cancellation);

        var everyone = await db.MessageDeliveries
            .Where(d => d.MessageBatchId == batchId)
            .Select(d => d.PersonId)
            .Distinct()
            .ToListAsync(cancellation);

        var have = received.ToHashSet();
        var mightHave = maybe.Where(id => !have.Contains(id)).ToHashSet();
        return new EarlierSend(
            batch.Id, batch.SentAt ?? batch.CreatedAt, batch.Subject, batch.Body, have)
        {
            MaybeReceived = mightHave,
            Missed = everyone.Where(id => !have.Contains(id) && !mightHave.Contains(id)).ToHashSet(),
            Interrupted = batch.SentAt is null,
        };
    }

    /// <summary>One send, counted — what the Send screen says once it has finished.</summary>
    public async Task<SendTally?> TallyAsync(Guid batchId, CancellationToken cancellation = default) =>
        (await db.MessageBatches.AsNoTracking().Where(b => b.Id == batchId)
            .Select(b => new
            {
                Sent = b.Deliveries.Count(d => d.Status == DeliveryStatus.Sent),
                Failed = b.Deliveries.Count(d => d.Status == DeliveryStatus.Failed),
                Maybe = b.Deliveries.Count(d => d.Status == DeliveryStatus.Pending),
                People = b.Deliveries.Select(d => d.PersonId).Distinct().Count(),
                Reached = b.Deliveries.Where(d => d.Status == DeliveryStatus.Sent)
                    .Select(d => d.PersonId).Distinct().Count(),
                LeftOut = b.Deliveries
                    .Where(d => !b.Deliveries.Any(o => o.PersonId == d.PersonId && o.Status != DeliveryStatus.Skipped))
                    .Select(d => d.PersonId).Distinct().Count(),
            })
            .ToListAsync(cancellation))
        .Select(t => new SendTally(t.Sent, t.Reached, t.People, t.Failed, t.LeftOut, t.Maybe))
        .FirstOrDefault();

    /// <summary>Sends that did not finish, newest first — what to offer to pick up from.</summary>
    public Task<List<Guid>> InterruptedAsync(CancellationToken cancellation = default) =>
        db.MessageBatches
            .Where(b => b.SentAt == null)
            .OrderByDescending(b => b.CreatedAt)
            .Select(b => b.Id)
            .ToListAsync(cancellation);

    /// <summary>The whole log as text, for pasting into a report or an email.</summary>
    public async Task<string> AsTextAsync(Guid batchId, CancellationToken cancellation = default)
    {
        var batch = await db.MessageBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == batchId, cancellation);
        if (batch is null) return "";

        var deliveries = await DeliveriesAsync(batchId, cancellation);
        var lines = deliveries.Select(d =>
            $"{d.PersonName}\t{d.ChannelLabel}\t{d.AddressForDisplay}\t{d.StatusLabel}\t{d.When}"
            + (d.Error is null ? "" : $"\t{d.Error}"));

        return string.Join(Environment.NewLine,
            [$"Sent {(batch.SentAt ?? batch.CreatedAt).ToLocalTime():d MMM yyyy, h:mm tt}",
             batch.AudienceDescription,
             "",
             batch.Body,
             "",
             .. lines]);
    }
}
