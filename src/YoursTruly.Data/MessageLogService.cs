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
    /// <summary>Messages that were with the sender when the send stopped, so nobody
    /// knows whether they went. Shown as "may have been sent", never as either.</summary>
    public int MaybeSent { get; init; }

    /// <summary>The send did not finish: the app was closed, it crashed, or the user
    /// stopped it. Everything it did get to is still on record.</summary>
    public bool Interrupted { get; init; }

    public int Total => Sent + Failed + Skipped + MaybeSent;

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
        (Failed == 0 && Skipped == 0 ? $"{Sent} sent" : $"{Sent} sent, {Failed} failed, {Skipped} skipped")
        + (MaybeSent > 0 ? $", {MaybeSent} may have been sent" : "")
        + (Interrupted ? " — stopped before it finished" : "");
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
    /// was in flight. It may have gone; it may not.</summary>
    public bool MaybeSent => Status == DeliveryStatus.Pending;

    public string When => At is { } at ? at.ToLocalTime().ToString("h:mm tt") : "—";

    public bool Delivered => Status == DeliveryStatus.Sent;
    public bool Wrong => Status is DeliveryStatus.Failed;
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
    /// people are in <see cref="EarlierSend.MaybeReceived"/> instead.</summary>
    public async Task<EarlierSend?> EarlierSendAsync(Guid batchId, CancellationToken cancellation = default)
    {
        var batch = await db.MessageBatches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == batchId, cancellation);
        if (batch is null) return null;

        var received = await db.MessageDeliveries
            .Where(d => d.MessageBatchId == batchId && d.Status == DeliveryStatus.Sent)
            .Select(d => d.PersonId)
            .Distinct()
            .ToListAsync(cancellation);

        var maybe = await db.MessageDeliveries
            .Where(d => d.MessageBatchId == batchId && d.Status == DeliveryStatus.Pending)
            .Select(d => d.PersonId)
            .Distinct()
            .ToListAsync(cancellation);

        var have = received.ToHashSet();
        return new EarlierSend(
            batch.Id, batch.SentAt ?? batch.CreatedAt, batch.Subject, batch.Body, have)
        {
            MaybeReceived = maybe.Where(id => !have.Contains(id)).ToHashSet(),
        };
    }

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
