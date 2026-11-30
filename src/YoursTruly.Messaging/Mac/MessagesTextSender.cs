using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Messaging.Twilio;

namespace YoursTruly.Messaging.Mac;

/// <summary>Sends texts through the Messages app on this Mac, the way Phone Link sends
/// them through an Android phone: the computer asks, the phone's own line delivers.
///
/// What this buys is the thing no messaging service can sell — the message genuinely
/// comes from the user's own number, and replies arrive in their own Messages app
/// rather than somewhere they would have to remember to check.
///
/// The cost is that a personal line is meant for person-to-person texting. Carriers
/// watch for bursts, so this is for a ward or a committee, not for all 427 people.
///
/// It leaves no gap of its own between texts. The gap belongs to the route, not to the
/// sender: <c>BroadcastService</c> spaces texts on this route out (see
/// <c>TextTransports.NeedsPacing</c>), and the Mac relay spaces out what it is asked to
/// send. A pause here as well only made every send slower.</summary>
public sealed class MessagesTextSender(IAppleScriptRunner runner) : IMessageSender
{
    public Channel Channel => Channel.Text;

    public bool IsConfigured => runner.IsAvailable;

    /// <summary>Into the conversation the user already has with this person, when there
    /// is one, and only otherwise by starting one.
    ///
    /// The order matters on macOS 26 Tahoe. Tahoe keeps every one-to-one conversation
    /// under an id starting "any;-;", and a message addressed the older way — to a
    /// participant of the iMessage account — was refused as Not Delivered on a Tahoe
    /// 26.4.1 Mac whose Messages app sent the same text by hand without trouble.
    /// Sending into the conversation by its id is what Messages itself does, and is
    /// what BlueBubbles tries first for the same reason. "iMessage;-;" and "SMS;-;" are
    /// the same ids before Tahoe. A send that errors has not gone, so trying the next
    /// way cannot deliver it twice.</summary>
    internal const string Script = """
        on run argv
            set phoneNumber to item 1 of argv
            set messageText to item 2 of argv
            tell application "Messages"
                repeat with prefix in {"any;-;", "iMessage;-;", "SMS;-;"}
                    try
                        send messageText to chat id ((prefix as text) & phoneNumber)
                        return "conversation"
                    end try
                end repeat
                try
                    set targetService to 1st account whose service type = iMessage
                    send messageText to participant phoneNumber of targetService
                    return "new imessage"
                on error
                    set targetService to 1st account whose service type = SMS
                    send messageText to participant phoneNumber of targetService
                    return "new text"
                end try
            end tell
        end run
        """;

    public async Task<SendOutcome> SendAsync(
        string address, OutgoingMessage message, CancellationToken cancellation = default)
    {
        if (!runner.IsAvailable)
            return SendOutcome.Stopped(OffAMac) with { Reason = MessagesReasons.NotAMac };

        if (!PhoneNumbers.IsDiallable(address))
            return SendOutcome.Failed(PhoneNumbers.Complaint(address));

        try
        {
            var result = await runner.RunAsync(Script, [address.Trim(), message.Body], cancellation);
            if (!result.Ok)
            {
                // What osascript said goes to the log, masked, and nowhere else: it is
                // error numbers and AppleScript, and it can quote the number back.
                Log.Record("messages.refused", Log.Details(
                    ("exit", result.ExitCode), ("said", Redact.Failure(result.Error))));
                return Explain(result.Error, address);
            }

            // Messages reports nothing back, so there is no id to record and no way to
            // know it reached the network. "Sent" here means "handed to Messages".
            return SendOutcome.Sent(null);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            // Messages had the request when it stopped answering, so the text may have
            // gone: not a failure, which "Try again" would send a second time.
            return SendOutcome.Unknown(
                $"Messages didn't answer within a minute, so the text to {address.Trim()} may or may not have gone. Look in Messages before sending to this person again, and quit and reopen Messages if it seems stuck.")
                with { Reason = MessagesReasons.NoAnswer, StopsRoute = true };
        }
        catch (Exception failure)
        {
            Log.Failure("messages.run", failure);
            return SendOutcome.Stopped(
                "Yours Truly could not ask the Messages app to send. Restart the Mac and try again.")
                with { Reason = MessagesReasons.Refused };
        }
    }

    private const string OffAMac =
        "Sending from the Messages app only works on a Mac. On Windows or Linux, choose another way on the Setup screen — through Yours Truly on a Mac, BlueBubbles, an Android phone, or Twilio.";

    public async Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default)
    {
        if (!runner.IsAvailable)
            return CredentialCheck.Broken(OffAMac);

        if (string.IsNullOrWhiteSpace(address))
            return CredentialCheck.Broken("Type your own mobile number into \u2018Your mobile\u2019 at the top of the Setup screen, so the test has somewhere to go.");

        var outcome = await SendAsync(
            address,
            new OutgoingMessage("", "This is a test from Yours Truly, sent through the Messages app on your Mac. Nobody else was sent anything."),
            cancellation);

        return outcome.Status == SendStatus.Sent
            ? CredentialCheck.Working($"Handed a test message to Messages for {address}. It should appear in your own conversation with yourself.")
            : CredentialCheck.Broken(outcome.Error ?? "Yours Truly could not send through Messages.");
    }

    /// <summary>Turns osascript's complaints into something to act on. The first one is
    /// almost always what has happened the first time somebody presses the button.
    /// Nothing osascript said is passed on.</summary>
    private static SendOutcome Explain(string stderr, string address)
    {
        if (stderr.Contains("Not authorized", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("-1743", StringComparison.Ordinal))
            return SendOutcome.Stopped(
                "macOS has not let Yours Truly control the Messages app yet. Open System Settings, go to Privacy & Security, then Automation, find Yours Truly and switch on Messages. Then try again.")
                with { Reason = MessagesReasons.NotAllowed };

        if (stderr.Contains("Application isn't running", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("-600", StringComparison.Ordinal))
            return SendOutcome.Stopped(
                "The Messages app is not running. Open Messages, make sure you are signed in, and try again.")
                with { Reason = MessagesReasons.NotRunning };

        if (stderr.Contains("Invalid handle", StringComparison.OrdinalIgnoreCase)
            || stderr.Contains("can't get participant", StringComparison.OrdinalIgnoreCase))
            return SendOutcome.Failed(
                $"Messages would not accept {address}. If that person has no iMessage, your iPhone has to be set up to forward text messages to this Mac — on the phone, Settings, Apps, Messages, Text Message Forwarding.")
                with { Reason = MessagesReasons.NotAccepted };

        return SendOutcome.Failed(
            $"Messages refused to send to {address}. Open Messages and look at your conversation with this person for what went wrong, then try again.")
            with { Reason = MessagesReasons.Refused };
    }
}
