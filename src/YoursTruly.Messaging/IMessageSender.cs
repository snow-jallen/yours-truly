using YoursTruly.Core.Domain;

namespace YoursTruly.Messaging;

/// <summary><see cref="Unknown"/> is for a message that was handed over and then lost
/// track of — a timeout after the request arrived, a connection dropped while waiting
/// for the answer, an answer that could not be checked. It may have gone, so it is
/// neither a failure (which "Try again" would send twice) nor a success.</summary>
public enum SendStatus { Sent = 1, Failed = 2, Skipped = 3, Unknown = 4 }

public sealed record SendOutcome(SendStatus Status, string? ProviderMessageId, string? Error, long? CostMicros)
{
    public static SendOutcome Sent(string? id, long? costMicros = null) => new(SendStatus.Sent, id, null, costMicros);

    /// <summary>The message is shown to the user as-is, so write it in plain language:
    /// what went wrong and what to do about it.</summary>
    public static SendOutcome Failed(string message) => new(SendStatus.Failed, null, message, null);

    public static SendOutcome Skipped(string why) => new(SendStatus.Skipped, null, why, null);

    /// <summary>The message may or may not have gone. Only for when it may really have
    /// gone — a request that never arrived anywhere is <see cref="Failed"/>. The message
    /// is shown to the user, so it says to look before sending to this person again.</summary>
    public static SendOutcome Unknown(string message) => new(SendStatus.Unknown, null, message, null);

    /// <summary>A failure that will happen to every message on this route until somebody
    /// fixes something — a wrong password, a spent daily allowance, a route not set up —
    /// so carrying on through the rest of the list would only fail again for each of
    /// them.</summary>
    public static SendOutcome Stopped(string message) => Failed(message) with { StopsRoute = true };

    /// <summary>True when nothing else should be tried on this route until somebody
    /// fixes what <see cref="Error"/> describes.</summary>
    public bool StopsRoute { get; init; }

    /// <summary>A fixed word for what kind of failure this was, for passing between
    /// computers. Never shown: <see cref="Error"/> is the sentence for that.</summary>
    public string? Reason { get; init; }
}

/// <summary>One message, in every form a channel might need.
///
/// The two voice fields are alternatives: a recording of the sender reading this
/// message, or the same words read aloud by Twilio. They belong to the message rather
/// than to the settings, because the script is the message — a recording made once and
/// kept in settings would be read out for every announcement thereafter.</summary>
public sealed record OutgoingMessage(
    string Subject,
    string Body,
    string? VoiceRecordingUrl = null,
    bool SpeakAloud = false);

/// <summary>The result of a Test button. <paramref name="Message"/> is shown to the
/// user, so it says what happened in their words, never a provider's error code.</summary>
public sealed record CredentialCheck(bool Ok, string Message)
{
    public static CredentialCheck Working(string message) => new(true, message);
    public static CredentialCheck Broken(string message) => new(false, message);
}

public interface IMessageSender
{
    Channel Channel { get; }

    /// <summary>False when the settings for this channel are missing or incomplete.</summary>
    bool IsConfigured { get; }

    Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken cancellation = default);

    /// <summary>Sends a real message to the user's own address or number, so that
    /// "Working" means it actually worked.</summary>
    Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default);
}
