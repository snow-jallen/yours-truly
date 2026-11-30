using System.Net;
using System.Text;
using System.Text.Json;
using YoursTruly.Core.Domain;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Android;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

public sealed class AndroidGatewayTests
{
    /// <summary>Captures the request the app actually puts on the wire. The phone is the
    /// one thing that cannot be tested here, so the shape of what it would receive is
    /// asserted instead — down to the field names the gateway app expects.</summary>
    private sealed class StubPhone(HttpStatusCode status = HttpStatusCode.Accepted, string body = """{"id":"abc123","state":"Pending"}""")
        : HttpMessageHandler
    {
        public HttpRequestMessage? Received { get; private set; }
        public string? ReceivedBody { get; private set; }
        public Exception? Throws { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (Throws is not null) throw Throws;
            Received = request;
            ReceivedBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status) { Content = new StringContent(body) };
        }
    }

    private static readonly AndroidGatewaySettings Configured = new()
    {
        BaseUrl = "http://192.168.1.44:8080",
        Username = "sms",
        Password = "secret",
    };

    private static AndroidGatewayTextSender Sender(StubPhone phone, AndroidGatewaySettings? settings = null) =>
        new(new HttpClient(phone), settings ?? Configured);

    private static OutgoingMessage Message(string body = "Dinner Friday at 6:30.") => new("", body);

    [Fact]
    public async Task Asks_the_phone_to_send_in_the_shape_the_gateway_app_expects()
    {
        var phone = new StubPhone();
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
        Assert.Equal("abc123", outcome.ProviderMessageId);

        Assert.Equal(HttpMethod.Post, phone.Received!.Method);
        Assert.Equal("http://192.168.1.44:8080/message", phone.Received.RequestUri!.ToString());

        var sent = JsonDocument.Parse(phone.ReceivedBody!).RootElement;
        Assert.Equal("Dinner Friday at 6:30.", sent.GetProperty("textMessage").GetProperty("text").GetString());
        Assert.Equal("+14355550101", sent.GetProperty("phoneNumbers")[0].GetString());
    }

    [Fact]
    public async Task Signs_in_to_the_phone_with_the_credentials_the_app_shows()
    {
        var phone = new StubPhone();
        await Sender(phone).SendAsync("+14355550101", Message());

        var auth = phone.Received!.Headers.Authorization!;
        Assert.Equal("Basic", auth.Scheme);
        Assert.Equal("sms:secret", Encoding.UTF8.GetString(Convert.FromBase64String(auth.Parameter!)));
    }

    [Fact]
    public async Task A_trailing_slash_on_the_address_does_not_produce_a_double_one()
    {
        var phone = new StubPhone();
        await Sender(phone, Configured with { BaseUrl = "http://192.168.1.44:8080/" })
            .SendAsync("+14355550101", Message());

        Assert.Equal("http://192.168.1.44:8080/message", phone.Received!.RequestUri!.ToString());
    }

    [Fact]
    public async Task A_phone_that_is_asleep_or_elsewhere_says_what_to_check()
    {
        var phone = new StubPhone { Throws = new HttpRequestException(HttpRequestError.ConnectionError, "connection refused") };
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("same Wi-Fi", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("its address changes", outcome.Error!, StringComparison.Ordinal);
    }

    public static TheoryData<Exception> LostAfterArriving => new()
    {
        new TaskCanceledException("timed out"),
        new HttpRequestException(HttpRequestError.ResponseEnded, "the phone hung up"),
    };

    [Theory]
    [MemberData(nameof(LostAfterArriving))]
    public async Task A_phone_that_stops_answering_after_taking_the_request_may_have_sent_it(Exception lost)
    {
        var phone = new StubPhone { Throws = lost };
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        // Not "failed": the phone may have queued it, and "Try again" would send it twice.
        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("may", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("before sending to this person again", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task Wrong_credentials_point_at_where_the_app_shows_them()
    {
        var phone = new StubPhone(HttpStatusCode.Unauthorized, "");
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.Contains("did not accept the username and password", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("401", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task What_the_phone_said_stays_off_the_screen(HttpStatusCode status)
    {
        var phone = new StubPhone(status, """{"message":"ERR_SMS_QUEUE_FULL code 7731"}""");
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("+14355550101", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("ERR_SMS", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("7731", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain(((int)status).ToString(), outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_nothing_here_recognises_does_not_quote_the_exception()
    {
        var phone = new StubPhone { Throws = new InvalidOperationException("Handler did not return a response message") };
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.DoesNotContain("Handler", outcome.Error!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("http://203.0.113.9:8080")]
    [InlineData("http://phone.example.com:8080")]
    public async Task A_plain_http_address_off_the_home_network_is_never_sent_the_password(string address)
    {
        var phone = new StubPhone();
        var outcome = await Sender(phone, Configured with { BaseUrl = address }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("trusted home network", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
        Assert.Null(phone.Received);
    }

    [Theory]
    [InlineData("http://100.84.1.5:8080")]
    [InlineData("192.168.1.44:8080")]
    [InlineData("https://phone.example.com")]
    public async Task A_home_tailscale_or_https_address_is_fine(string address)
    {
        var phone = new StubPhone();
        var outcome = await Sender(phone, Configured with { BaseUrl = address }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
    }

    [Fact]
    public async Task An_address_pointing_at_the_wrong_thing_says_so()
    {
        var phone = new StubPhone(HttpStatusCode.NotFound, "");
        var outcome = await Sender(phone).SendAsync("+14355550101", Message());

        Assert.Contains("not the SMS Gateway app", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_is_sent_before_the_phone_has_been_set_up()
    {
        var phone = new StubPhone();
        var sender = Sender(phone, new AndroidGatewaySettings());

        Assert.False(sender.IsConfigured);
        var outcome = await sender.SendAsync("+14355550101", Message());

        Assert.Contains("Local Server on", outcome.Error!, StringComparison.Ordinal);
        Assert.Null(phone.Received);
    }

    [Fact]
    public async Task A_number_that_cannot_be_dialled_never_reaches_the_phone()
    {
        var phone = new StubPhone();
        var outcome = await Sender(phone).SendAsync("555-0144", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Null(phone.Received);
    }

    [Fact]
    public async Task The_test_button_sends_through_the_phone_to_the_users_own_number()
    {
        var phone = new StubPhone();
        var check = await Sender(phone).TestAsync("+14355550164");

        Assert.True(check.Ok);
        var sent = JsonDocument.Parse(phone.ReceivedBody!).RootElement;
        Assert.Equal("+14355550164", sent.GetProperty("phoneNumbers")[0].GetString());
    }

    [Fact]
    public void It_is_a_text_sender_like_any_other()
    {
        Assert.Equal(Channel.Text, Sender(new StubPhone()).Channel);
    }
}
