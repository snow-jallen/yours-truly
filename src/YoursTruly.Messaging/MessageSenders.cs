using YoursTruly.Core.Domain;
using YoursTruly.Messaging.Android;
using YoursTruly.Messaging.BlueBubbles;
using YoursTruly.Messaging.Email;
using YoursTruly.Messaging.Mac;
using YoursTruly.Messaging.Relay;
using YoursTruly.Messaging.Settings;
using YoursTruly.Messaging.Twilio;

namespace YoursTruly.Messaging;

/// <summary>The one place a sender is built from the settings — for the Send screen,
/// for each Test button in Setup, and for the Mac relay.
///
/// They share one <see cref="HttpClient"/>, made once. A client per send was a pool of
/// connections per send, never closed. Each sender sets its own time limit per request
/// (a phone on the home network should answer in seconds; BlueBubbles may wait two
/// minutes for Messages), and the client's own timeout is only a backstop above all of
/// them.</summary>
public static class MessageSenders
{
    /// <summary>Above every sender's own limit; only reached by a request that set none.</summary>
    public static readonly TimeSpan Backstop = TimeSpan.FromMinutes(3);

    /// <summary>More than any answer a sender reads: they are all a few hundred bytes of
    /// JSON. A wrong address that turns out to be a web server cannot fill memory.</summary>
    public const int LargestAnswer = 1024 * 1024;

    private static readonly Lazy<HttpClient> Shared = new(() => NewHttpClient());

    public static HttpClient Http => Shared.Value;

    public static HttpClient NewHttpClient(HttpMessageHandler? handler = null) =>
        new(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) })
        {
            Timeout = Backstop,
            MaxResponseContentBufferSize = LargestAnswer,
        };

    /// <summary>Everything the Send screen needs, one sender per channel.</summary>
    public static IReadOnlyDictionary<Channel, IMessageSender> For(AppSettings settings, HttpClient? http = null) =>
        new Dictionary<Channel, IMessageSender>
        {
            [Channel.Email] = Email(settings),
            [Channel.Text] = Text(settings, http),
            [Channel.Voice] = Voice(settings, http),
        };

    public static IMessageSender Email(AppSettings settings) =>
        new EmailSender(new SmtpTransport(), settings.EmailAs);

    /// <summary>Texts, by whichever route <see cref="AppSettings.TextVia"/> says.</summary>
    public static IMessageSender Text(AppSettings settings, HttpClient? http = null)
    {
        http ??= Http;
        return settings.TextVia switch
        {
            TextTransport.MacMessages => ThisMacsMessages(),
            TextTransport.AndroidGateway => new AndroidGatewayTextSender(http, settings.AndroidGateway),
            TextTransport.MacRelay => new RelayTextSender(http, settings.MacRelay),
            TextTransport.BlueBubbles => new BlueBubblesTextSender(http, settings.BlueBubbles),
            _ => new TextSender(TwilioGateway.For(settings.Twilio, http), settings.Twilio),
        };
    }

    public static VoiceSender Voice(AppSettings settings, HttpClient? http = null) =>
        new(TwilioGateway.For(settings.Twilio, http ?? Http), settings.Twilio);

    /// <summary>The Messages app on the Mac this is running on.</summary>
    public static IMessageSender ThisMacsMessages() => new MessagesTextSender(new AppleScriptRunner());

    /// <summary>A relay sender for a Mac given directly rather than from the settings —
    /// Setup's test of this Mac's own relay.</summary>
    public static RelayTextSender Relay(MacRelaySettings relay, HttpClient? http = null) =>
        new(http ?? Http, relay);
}
