using YoursTruly.Core.Domain;

namespace YoursTruly.Data.Entities;

/// <summary>One message written once and delivered across several channels.</summary>
public class MessageBatch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Used for e-mail only; texts and calls have no subject.</summary>
    public string? Subject { get; set; }
    public required string Body { get; set; }

    /// <summary>Audio played to people who prefer a call.</summary>
    public string? VoiceRecordingPath { get; set; }

    /// <summary>How the audience was chosen, in the words shown at the time,
    /// e.g. "U12 Blue (41)".</summary>
    public required string AudienceDescription { get; set; }

    /// <summary>The first send of this same message, when this one finishes it — "Try
    /// again", "Send to the rest", "Send this to more people". Always the first of the
    /// chain, never a later link, so every send of one message is that send plus the
    /// ones pointing at it. Who has a message is counted across the chain: otherwise a
    /// stopped send keeps offering "Send to the rest" after the rest have it.</summary>
    public Guid? FollowsBatchId { get; set; }

    public List<MessageDelivery> Deliveries { get; set; } = [];
}

public enum DeliveryStatus { Pending = 1, Sent = 2, Failed = 3, Skipped = 4 }

public class MessageDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MessageBatchId { get; set; }
    public MessageBatch? MessageBatch { get; set; }

    public Guid PersonId { get; set; }
    public Person? Person { get; set; }

    public Channel Channel { get; set; }

    /// <summary>The address actually used, kept even if the person later changes it.</summary>
    public required string Address { get; set; }

    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public string? ProviderMessageId { get; set; }

    /// <summary>Plain-language failure, shown to the user as-is.</summary>
    public string? Error { get; set; }
    public DateTimeOffset? SentAt { get; set; }

    /// <summary>Provider charge in millionths of a dollar; null until the provider says.</summary>
    public long? CostMicros { get; set; }
}
