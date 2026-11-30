using YoursTruly.Core.Domain;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Android;
using YoursTruly.Messaging.BlueBubbles;
using YoursTruly.Messaging.Email;
using YoursTruly.Messaging.Mac;
using YoursTruly.Messaging.Relay;
using YoursTruly.Messaging.Settings;
using YoursTruly.Messaging.Twilio;

namespace YoursTruly.Tests;

/// <summary>The one place senders are built, for the Send screen, Setup's Test buttons
/// and the Mac relay alike.</summary>
public sealed class MessageSendersTests
{
    [Theory]
    [InlineData(TextTransport.Twilio, typeof(TextSender))]
    [InlineData(TextTransport.MacMessages, typeof(MessagesTextSender))]
    [InlineData(TextTransport.AndroidGateway, typeof(AndroidGatewayTextSender))]
    [InlineData(TextTransport.BlueBubbles, typeof(BlueBubblesTextSender))]
    [InlineData(TextTransport.MacRelay, typeof(RelayTextSender))]
    public void Texts_go_by_the_route_the_settings_choose(TextTransport via, Type expected)
    {
        var senders = MessageSenders.For(new AppSettings { TextVia = via });

        Assert.IsType(expected, senders[Channel.Text]);
        Assert.IsType<EmailSender>(senders[Channel.Email]);
        Assert.IsType<VoiceSender>(senders[Channel.Voice]);
    }

    [Fact]
    public void Every_sender_shares_one_http_client_with_a_bounded_answer()
    {
        Assert.Same(MessageSenders.Http, MessageSenders.Http);
        Assert.Equal(MessageSenders.LargestAnswer, MessageSenders.Http.MaxResponseContentBufferSize);
        Assert.True(MessageSenders.Http.Timeout > BlueBubblesTextSender.Patience);
        Assert.True(MessageSenders.Http.Timeout > RelayTextSender.Patience);
    }

    [Theory]
    [InlineData("http://localhost:1234", true)]
    [InlineData("http://192.168.1.20:1234", true)]
    [InlineData("http://10.0.0.5", true)]
    [InlineData("http://[fe80::1]:1234", true)]
    [InlineData("http://100.84.1.5:1234", true)]
    [InlineData("http://[fd7a:115c:a1e0::1]:1234", true)]
    [InlineData("http://office-mac:1234", true)]
    [InlineData("http://office-mac.local:1234", true)]
    [InlineData("http://office-mac.tail1234.ts.net:1234", true)]
    [InlineData("https://abc.trycloudflare.com", true)]
    [InlineData("http://abc.trycloudflare.com", false)]
    [InlineData("http://203.0.113.9:1234", false)]
    [InlineData("http://[2001:db8::1]:1234", false)]
    public void Plain_http_is_only_for_somewhere_that_cannot_be_the_internet(string address, bool safe)
    {
        Assert.Equal(safe, PlainHttp.IsSafe(new Uri(address)));
    }
}
