using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Messaging.Mac;
using YoursTruly.Messaging.Settings;
using YoursTruly.Messaging.Twilio;

namespace YoursTruly.Messaging.Relay;

/// <summary>What a Mac said when asked whether it is there: the version it runs, whether
/// it is paused, and how much of its allowance is left. <see cref="Message"/> is a
/// sentence to show either way.</summary>
public sealed record RelayStatus(
    bool Ok, string Message, string? Version = null, bool Paused = false, int? HourLeft = null, int? DayLeft = null);

/// <summary>Sends texts by asking Yours Truly on a Mac — one with "Let my other computers
/// text through this Mac" switched on — to send them from that Mac's Messages app.
///
/// The same arrangement as sending through Messages on this Mac, except the Mac is
/// reached over the network: so this works from Windows or Linux, or from home while
/// the Mac is at the office. iMessages go from the Mac itself; texts to people without
/// iMessage are relayed through the user's iPhone, which has to be on and online but
/// need not be anywhere near the Mac.
///
/// The key never goes on the wire. Each request is signed with it, and each answer has
/// to come back signed with it too, or it is not believed — see
/// <see cref="RelaySignature"/>.</summary>
public sealed class RelayTextSender(HttpClient http, MacRelaySettings settings, TimeProvider? clock = null) : IMessageSender
{
    /// <summary>How long one request may take. The Mac sends one text at a time and
    /// leaves a few seconds after each, so a request can wait behind another computer's,
    /// and Messages itself is given a minute.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromMinutes(2.5);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Channel Channel => Channel.Text;

    public bool IsConfigured => settings.IsComplete;

    public async Task<SendOutcome> SendAsync(
        string address, OutgoingMessage message, CancellationToken cancellation = default)
    {
        if (!IsConfigured)
            return SendOutcome.Stopped(
                "Yours Truly does not know where your Mac is yet. On the Mac, open Yours Truly's Setup, switch on “Let my other computers text through this Mac”, and copy the address and key it shows onto this computer's Setup screen.");

        if (!PhoneNumbers.IsDiallable(address))
            return SendOutcome.Failed(PhoneNumbers.Complaint(address));

        var number = address.Trim();
        try
        {
            var body = JsonSerializer.SerializeToUtf8Bytes(new RelayTextRequest(number, message.Body));
            var reply = await AskAsync(HttpMethod.Post, RelayProtocol.TextPath, body, cancellation);

            if (reply.Signed && reply.Status == HttpStatusCode.OK && reply.Answer?.Sent == true)
                return SendOutcome.Sent(null);

            return Failure(reply, number);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            // The Mac had the request and was slow, or the answer was lost on the way:
            // it may have gone, so this is not a failure "Try again" should send twice.
            return SendOutcome.Unknown(
                $"Your Mac took too long to answer about {number}. It may still have sent it — look in Messages on the Mac before sending to this person again.");
        }
        catch (HttpRequestException failure) when (NeverArrived.Is(failure))
        {
            return SendOutcome.Stopped(Unreachable);
        }
        catch (HttpRequestException)
        {
            return SendOutcome.Unknown(
                $"The connection to your Mac dropped while it was dealing with the text to {number}, so it may or may not have gone. Look in Messages on the Mac before sending to this person again.")
                with { StopsRoute = true };
        }
        catch (Exception e)
        {
            Log.Failure("relay.ask", e);
            return SendOutcome.Stopped(
                $"Yours Truly could not reach your Mac at {settings.Address.Trim()}. Check the address on the Setup screen.");
        }
    }

    /// <summary>Asks the Mac whether it is there, without sending anything: the version
    /// it runs, whether it is paused, and how many more texts it will send this hour
    /// and today.</summary>
    public async Task<RelayStatus> PingAsync(CancellationToken cancellation = default)
    {
        if (!IsConfigured)
            return new RelayStatus(false, "Fill in your Mac's address and key first, then try again.");

        try
        {
            var reply = await AskAsync(HttpMethod.Get, RelayProtocol.PingPath, null, cancellation);
            if (reply is { Signed: true, Status: HttpStatusCode.OK, Answer: { } a })
            {
                var paused = a.Paused == true;
                return new RelayStatus(true,
                    paused
                        ? "Your Mac is there, but has paused texting for other computers. Click the Yours Truly icon in the Mac's menu bar and choose Resume."
                        : $"Your Mac is there and will send {a.HourLeft} more texts this hour and {a.DayLeft} more today.",
                    a.Version, paused, a.HourLeft, a.DayLeft);
            }

            return new RelayStatus(false, Failure(reply, number: null).Error!);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException)
        {
            return new RelayStatus(false, Unreachable);
        }
        catch (Exception e)
        {
            Log.Failure("relay.ping", e);
            return new RelayStatus(false,
                $"Yours Truly could not reach your Mac at {settings.Address.Trim()}. Check the address on the Setup screen.");
        }
    }

    public async Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default)
    {
        if (!IsConfigured)
            return CredentialCheck.Broken("Fill in your Mac's address and key first, then try again.");

        if (string.IsNullOrWhiteSpace(address))
            return CredentialCheck.Broken("Type your own mobile number into \u2018Your mobile\u2019 at the top of the Setup screen, so the test has somewhere to go.");

        var outcome = await SendAsync(
            address,
            new OutgoingMessage("", "This is a test from Yours Truly, sent through Messages on your Mac. Nobody else was sent anything."),
            cancellation);

        return outcome.Status == SendStatus.Sent
            ? CredentialCheck.Working($"Your Mac sent a test message to {address}. It should appear in your own conversation with yourself.")
            : CredentialCheck.Broken(outcome.Error ?? "Your Mac would not send the test message.");
    }

    // --- one signed request, and its answer ---------------------------------------------

    /// <summary><paramref name="FromASigningMac"/>: the answer carries the time, as every
    /// answer from a Mac that signs does, signed or not. One from before signing has none.</summary>
    private sealed record Reply(HttpStatusCode Status, RelayAnswer? Answer, bool Signed, bool FromASigningMac);

    private async Task<Reply> AskAsync(HttpMethod method, string path, byte[]? body, CancellationToken cancellation)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        patience.CancelAfter(Patience);

        var uri = new Uri($"{Root}{path}");
        var time = _clock.GetUtcNow().ToUnixTimeSeconds();
        var nonce = RelaySignature.NewNonce();

        using var request = new HttpRequestMessage(method, uri);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        request.Headers.Add(RelaySignature.TimeHeader, time.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(RelaySignature.NonceHeader, nonce);
        request.Headers.Add(RelaySignature.SignatureHeader,
            RelaySignature.ForRequest(settings.Key, method.Method, uri.AbsolutePath, time, nonce, body ?? []));

        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, patience.Token);
        var bytes = await ReadAsync(response, patience.Token);

        var saysSigned = response.Headers.TryGetValues(RelaySignature.SignatureHeader, out var signatures);
        var fromASigningMac = saysSigned || response.Headers.Contains(RelaySignature.TimeHeader);
        var signed = saysSigned
            && bytes is not null
            && response.Headers.TryGetValues(RelaySignature.TimeHeader, out var times)
            && RelaySignature.TryReadTime(times.FirstOrDefault(), out var answeredAt)
            && RelaySignature.Same(signatures!.FirstOrDefault(),
                RelaySignature.ForAnswer(settings.Key, (int)response.StatusCode, answeredAt, nonce, bytes));

        return new Reply(response.StatusCode, Parse(bytes), signed, fromASigningMac);
    }

    /// <summary>At most what the Mac ever sends, so a wrong address cannot pour a web
    /// page into memory.</summary>
    private static async Task<byte[]?> ReadAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        if (response.Content.Headers.ContentLength > RelayProtocol.LargestBody) return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellation);
        var buffer = new byte[RelayProtocol.LargestBody + 1];
        var read = 0;
        int got;
        while (read < buffer.Length && (got = await stream.ReadAsync(buffer.AsMemory(read), cancellation)) > 0)
            read += got;
        return read > RelayProtocol.LargestBody ? null : buffer[..read];
    }

    private static RelayAnswer? Parse(byte[]? bytes)
    {
        if (bytes is null) return null;
        try
        {
            return JsonSerializer.Deserialize<RelayAnswer>(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // --- what went wrong, in words -------------------------------------------------

    /// <summary>What went wrong. Only a signed answer is believed about whether a text
    /// went: the Mac signs only once it has checked the request's own signature, so a
    /// refusal made before then — a wrong key, a lockout, a busy Mac — reaches this
    /// computer unsigned, and so does anything from something pretending to be the Mac.
    /// Something sitting between the two could pass the request on, let the Mac send it,
    /// and hand back a refusal of its own. So an unsigned answer is passed on as a hint
    /// about what to fix, never as "nothing was sent".</summary>
    private SendOutcome Failure(Reply reply, string? number)
    {
        var reason = reply.Answer?.Reason;
        if (reply.Signed && !(reason is { } r && OnlyBeforeTheKey.Contains(r))) return Explain(reply.Answer, number);

        Log.Record("relay.unsigned", Log.Details(("status", (int)reply.Status), ("reason", reason)));
        var advice = UncheckedAdvice(reply);

        // Asking whether the Mac is there sends nothing, so there is nothing to doubt.
        if (number is null) return SendOutcome.Stopped(advice);

        return SendOutcome.Unknown(
            $"{advice} The Mac's answer couldn't be checked, so the text to {number} may or may not have gone. Look in Messages on the Mac before sending to this person again.")
            with { StopsRoute = reason != RelayReasons.Busy };
    }

    /// <summary>Refusals the Mac only ever makes before it has checked the request's
    /// signature, and so never signs. A Mac from before that rule did sign them, over a
    /// request it had not checked, so one arriving signed is treated as unsigned.</summary>
    private static readonly HashSet<string> OnlyBeforeTheKey = new(StringComparer.Ordinal)
    {
        RelayReasons.WrongKey, RelayReasons.LockedOut, RelayReasons.NotPrivate,
    };

    /// <summary>What an unsigned answer suggests is wrong, without saying anything about
    /// whether the text went.</summary>
    private string UncheckedAdvice(Reply reply)
    {
        var reason = reply.Answer?.Reason;
        if (reply.Answer is null)
            return $"That address reached something, but not Yours Truly on a Mac. Check it matches what the Mac's Setup screen shows, including the port — usually {RelayProtocol.DefaultPort}.";

        // A Mac from before signing says the key is wrong to a request that carries no
        // key, and signs nothing.
        if (!reply.FromASigningMac && reason == RelayReasons.WrongKey)
            return "Your Mac is running an older Yours Truly. Update Yours Truly on the Mac, then try again — both computers need the same version.";

        return reason switch
        {
            RelayReasons.WrongKey =>
                "Your Mac did not accept the key. Copy it again from Setup on the Mac — it changes if somebody pressed “Make a new key” there.",
            RelayReasons.LockedOut =>
                "Your Mac has stopped answering this computer for a few minutes after too many wrong keys. Check the key on the Setup screen, wait ten minutes, and try again.",
            RelayReasons.NotPrivate =>
                "Your Mac only answers computers on its own network or on your Tailscale network, and this computer is neither — or it came through a proxy or tunnel, which the Mac does not trust. Join the same Wi-Fi as the Mac, or put both on Tailscale and use the Mac's Tailscale address.",
            RelayReasons.BadRequest =>
                "Your Mac did not understand the request. Update Yours Truly on both computers to the same version.",
            RelayReasons.Busy =>
                "Your Mac said it was too busy to take this text. Wait a minute before sending more.",
            _ =>
                $"Something at {settings.Address.Trim()} answered, but could not prove it was your Mac. Check the address and key on the Setup screen.",
        };
    }

    private static SendOutcome Explain(RelayAnswer? answer, string? number)
    {
        var to = number ?? "this person";
        return answer?.Reason switch
        {
            RelayReasons.Paused => SendOutcome.Stopped(
                "Your Mac has paused texting for other computers. Click the Yours Truly icon in the Mac's menu bar and choose Resume."),
            RelayReasons.Hour => SendOutcome.Stopped(
                $"Your Mac has sent {answer.Limit} texts in the last hour, the most it allows, so it stopped here to keep your number from being flagged as spam. Send the rest in an hour."),
            RelayReasons.Day => SendOutcome.Stopped(
                $"Your Mac has sent {answer.Limit} texts today, the most it allows, so it stopped here to keep your number from being flagged as spam. Send the rest tomorrow."),
            RelayReasons.Update => SendOutcome.Stopped(
                "Your Mac and this computer are running different versions of Yours Truly. Update Yours Truly on both, then try again."),
            RelayReasons.Clock => SendOutcome.Stopped(
                "This computer's clock and your Mac's disagree by more than a minute, and the Mac refuses requests it cannot tell are fresh. Set both computers to set the time automatically, in their Date & Time settings, and try again."),
            RelayReasons.BeforeStart => SendOutcome.Failed(
                $"Your Mac has only just started texting for other computers, and turned down the request for {to} because this computer signed it a moment before that, so nothing was sent. This computer's clock may be a little behind the Mac's. Try again in a minute."),
            // The Mac had already had a request with this one-time number, so this copy
            // was not sent — but the first one may have been.
            RelayReasons.Replay => SendOutcome.Unknown(
                $"Your Mac had already been handed this request for {to} once, so it did not act on it again — but it may have sent the text the first time. Look in Messages on the Mac before sending to this person again."),
            RelayReasons.Busy =>
                SendOutcome.Failed($"Your Mac was busy sending other texts and nothing was sent to {to}. Try again in a minute."),
            RelayReasons.BadRequest => SendOutcome.Stopped(
                "Your Mac did not understand the request. Update Yours Truly on both computers to the same version."),

            MessagesReasons.NotAllowed => SendOutcome.Stopped(
                "macOS on your Mac has not let Yours Truly control the Messages app yet. On the Mac, open System Settings, go to Privacy & Security, then Automation, find Yours Truly and switch on Messages. Then try again."),
            MessagesReasons.NotRunning => SendOutcome.Stopped(
                "The Messages app is not running on your Mac. Open Messages on the Mac, make sure you are signed in, and try again."),
            MessagesReasons.NotAccepted => SendOutcome.Failed(
                $"Messages on your Mac would not accept {to}. If that person has no iMessage, your iPhone has to be set up to forward text messages to the Mac — on the phone, Settings, Apps, Messages, Text Message Forwarding."),
            MessagesReasons.NoAnswer => SendOutcome.Unknown(
                $"Messages on your Mac did not answer within a minute, so the text to {to} may or may not have gone. Look in Messages on the Mac before sending to this person again, and restart Messages there if it seems stuck.")
                with { StopsRoute = true },
            MessagesReasons.NotAMac => SendOutcome.Stopped(
                "The computer at that address is not a Mac, so it has no Messages app to send from. Check the address on the Setup screen."),
            MessagesReasons.Refused =>
                SendOutcome.Failed($"Messages on your Mac would not send to {to}. Look in Messages on the Mac for what went wrong, then try again."),

            _ => SendOutcome.Failed($"Your Mac would not send to {to}. Update Yours Truly on both computers and try again."),
        };
    }

    /// <summary>The address as people paste it: spaces either side, a trailing slash, no
    /// http:// on the front, or no port — in which case it is the relay's usual one.</summary>
    private string Root
    {
        get
        {
            var root = settings.Address.Trim().TrimEnd('/');
            if (!root.Contains("://", StringComparison.Ordinal)) root = $"http://{root}";
            var saysPort = System.Text.RegularExpressions.Regex.IsMatch(
                root, @"^[a-zA-Z]+://(\[[^\]]+\]|[^/:]+):\d+");
            return saysPort
                ? root
                : new UriBuilder(root) { Port = RelayProtocol.DefaultPort }.Uri.ToString().TrimEnd('/');
        }
    }

    private string Unreachable =>
        $"Yours Truly could not reach your Mac at {settings.Address.Trim()}. Check the Mac is awake and logged in, that “Let my other computers text through this Mac” is still on in its Setup, and that this computer is on the same network or the same Tailscale network as the Mac.";
}
