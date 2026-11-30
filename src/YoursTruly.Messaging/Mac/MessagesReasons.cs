namespace YoursTruly.Messaging.Mac;

/// <summary>The kinds of failure the Messages app on a Mac can have, as fixed words. They
/// travel as <see cref="SendOutcome.Reason"/>, and the relay sends nothing else back
/// about a failure — so the computer that asked can say what happened in its own
/// sentence, and nothing Messages or osascript said ever crosses the network.</summary>
public static class MessagesReasons
{
    /// <summary>macOS has not let Yours Truly control Messages.</summary>
    public const string NotAllowed = "messages-not-allowed";

    public const string NotRunning = "messages-not-running";

    /// <summary>Messages would not take this number — usually no iMessage and no Text
    /// Message Forwarding.</summary>
    public const string NotAccepted = "messages-not-accepted";

    /// <summary>Messages did not answer in time. The text may or may not have gone.</summary>
    public const string NoAnswer = "messages-no-answer";

    /// <summary>Any other refusal.</summary>
    public const string Refused = "messages-refused";

    public const string NotAMac = "not-a-mac";

    public static readonly IReadOnlySet<string> All =
        new HashSet<string>(StringComparer.Ordinal) { NotAllowed, NotRunning, NotAccepted, NoAnswer, Refused, NotAMac };
}
