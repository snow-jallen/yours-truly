using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using YoursTruly.Core.Domain;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Mac;
using YoursTruly.Messaging.Relay;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>The Mac end and the asking end of "Let my other computers text through this
/// Mac", run against each other for real over this machine's loopback. Only the Messages
/// app itself is stood in for.</summary>
public sealed class RelayTests : IAsyncDisposable
{
    /// <summary>Stands in for the Mac's Messages app.</summary>
    private sealed class StubMessages : IMessageSender
    {
        public List<(string To, string Text, DateTimeOffset At)> Sent { get; } = [];
        public SendOutcome? Refuse { get; init; }
        public Channel Channel => Channel.Text;
        public bool IsConfigured => true;

        public Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken cancellation = default)
        {
            if (Refuse is not null) return Task.FromResult(Refuse);
            lock (Sent) Sent.Add((address, message.Body, DateTimeOffset.UtcNow));
            return Task.FromResult(SendOutcome.Sent(null));
        }

        public Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default) =>
            throw new NotSupportedException();
    }

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private const string Key = "ABCDE-FGHJK-MNPQR-STUVW-XYZ23";

    private readonly List<RelayServer> _servers = [];

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private RelayServer Mac(
        IMessageSender messages, SendAllowance? allowance = null, TimeProvider? clock = null,
        Func<IPAddress, IPAddress, bool>? allowed = null, TimeSpan? gap = null)
    {
        var server = new RelayServer(Key, messages, allowance, 0, "localhost", clock, allowed, "1.0.99",
            gap: () => gap ?? TimeSpan.Zero);
        server.Start();
        _servers.Add(server);
        return server;
    }

    private static RelayTextSender Asker(RelayServer mac, string key = Key, TimeProvider? clock = null) =>
        new(new HttpClient(), new MacRelaySettings { Address = $"http://localhost:{mac.Port}", Key = key }, clock);

    private static OutgoingMessage Message(string body = "Dinner Friday at 6:30.") => new("", body);

    /// <summary>A request built by hand, signed the way Yours Truly signs one, for the
    /// cases the real sender would never produce.</summary>
    private static HttpRequestMessage Signed(
        RelayServer mac, HttpMethod method, string path, string? body = null, string key = Key,
        DateTimeOffset? at = null, string? nonce = null, string contentType = "application/json")
    {
        var bytes = body is null ? [] : Encoding.UTF8.GetBytes(body);
        var time = (at ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        nonce ??= RelaySignature.NewNonce();

        var request = new HttpRequestMessage(method, $"http://localhost:{mac.Port}{path}");
        if (body is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        }
        request.Headers.Add(RelaySignature.TimeHeader, time.ToString(CultureInfo.InvariantCulture));
        request.Headers.Add(RelaySignature.NonceHeader, nonce);
        request.Headers.Add(RelaySignature.SignatureHeader,
            RelaySignature.ForRequest(key, method.Method, path, time, nonce, bytes));
        return request;
    }

    private static HttpRequestMessage SignedText(
        RelayServer mac, string key = Key, DateTimeOffset? at = null, string? nonce = null) =>
        Signed(mac, HttpMethod.Post, RelayProtocol.TextPath, """{"to":"+14355550101","text":"Hello"}""", key, at, nonce);

    private static async Task<(HttpStatusCode Status, RelayAnswer? Answer)> AskAsync(HttpRequestMessage request)
    {
        using var http = new HttpClient();
        using var response = await http.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<RelayAnswer>());
    }

    // --- end to end ------------------------------------------------------------------

    [Fact]
    public async Task A_text_asked_for_on_one_computer_is_sent_by_the_macs_messages_app()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
        var sent = Assert.Single(messages.Sent);
        Assert.Equal(("+14355550101", "Dinner Friday at 6:30."), (sent.To, sent.Text));
    }

    [Fact]
    public async Task A_wrong_key_sends_nothing_and_says_where_to_find_the_right_one()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var outcome = await Asker(mac, "WRONG-WRONG-WRONG-WRONG-WRONG").SendAsync("+14355550101", Message());

        // The refusal cannot be signed with a key this computer holds, so all it can be
        // taken as is a hint: it may have come from something pretending to be the Mac.
        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("did not accept the key", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("couldn't be checked", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task The_key_is_forgiving_about_case_and_dashes_but_nothing_else()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var outcome = await Asker(mac, " abcdefghjkmnpqrstuvwxyz23 ").SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
    }

    [Fact]
    public async Task Too_many_wrong_keys_locks_that_computer_out_even_with_the_right_one()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        for (var i = 0; i < RelayServer.WrongKeysAllowed; i++)
            await Asker(mac, "WRONG").SendAsync("+14355550101", Message());

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Contains("too many wrong keys", outcome.Error!, StringComparison.Ordinal);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task The_lockout_lifts_after_a_while()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
        var messages = new StubMessages();
        var mac = Mac(messages, clock: clock);

        for (var i = 0; i < RelayServer.WrongKeysAllowed; i++)
            await Asker(mac, "WRONG", clock).SendAsync("+14355550101", Message());

        clock.Now += RelayServer.LockoutWindow;
        var outcome = await Asker(mac, clock: clock).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
    }

    [Fact]
    public async Task A_request_from_outside_the_network_is_refused_before_the_key_is_looked_at()
    {
        var messages = new StubMessages();
        var mac = Mac(messages, allowed: (_, _) => false);

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Contains("own network or on your Tailscale network", outcome.Error!, StringComparison.Ordinal);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task While_paused_nothing_goes_and_it_says_how_to_resume()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        mac.Paused = true;

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Contains("choose Resume", outcome.Error!, StringComparison.Ordinal);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task Past_the_hourly_allowance_it_stops_and_says_when_the_rest_can_go()
    {
        var messages = new StubMessages();
        var mac = Mac(messages, new SendAllowance(perHour: 2, perDay: 10));
        var asker = Asker(mac);

        await asker.SendAsync("+14355550101", Message());
        await asker.SendAsync("+14355550102", Message());
        var third = await asker.SendAsync("+14355550103", Message());

        Assert.Equal(2, messages.Sent.Count);
        Assert.Contains("sent 2 texts in the last hour", third.Error!, StringComparison.Ordinal);
        Assert.True(third.StopsRoute);
    }

    [Fact]
    public async Task When_messages_on_the_mac_refuses_only_the_kind_of_refusal_crosses_the_network()
    {
        var messages = new StubMessages
        {
            Refuse = SendOutcome.Stopped("execution error: Messages got an error: Application isn't running. (-600)")
                with { Reason = MessagesReasons.NotRunning },
        };
        var mac = Mac(messages);

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("Messages app is not running on your Mac", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("-600", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("execution error", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task A_refusal_the_mac_cannot_name_becomes_a_general_sentence_not_its_words()
    {
        var messages = new StubMessages { Refuse = SendOutcome.Failed("Something odd happened (-1728) to +14355550101") };
        var mac = Mac(messages);

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Contains("Messages on your Mac would not send", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("-1728", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("odd", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Each_text_is_counted_for_the_menu_bar()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        var handled = 0;
        mac.TextHandled += _ => Interlocked.Increment(ref handled);

        await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Equal(1, handled);
        Assert.Equal(1, mac.Allowance.SentToday);
    }

    [Fact]
    public async Task Texts_from_two_computers_at_once_go_out_one_at_a_time()
    {
        var inside = 0;
        var most = 0;
        var slow = new SlowMessages(() =>
        {
            var now = Interlocked.Increment(ref inside);
            most = Math.Max(most, now);
        }, () => Interlocked.Decrement(ref inside));
        var mac = Mac(slow);

        await Task.WhenAll(Enumerable.Range(0, 4)
            .Select(i => Asker(mac).SendAsync($"+1435555010{i}", Message())));

        Assert.Equal(1, most);
    }

    [Fact]
    public async Task The_mac_leaves_its_own_gap_between_texts_whoever_asks()
    {
        var messages = new StubMessages();
        var mac = Mac(messages, gap: TimeSpan.FromMilliseconds(400));

        await Task.WhenAll(Asker(mac).SendAsync("+14355550101", Message()), Asker(mac).SendAsync("+14355550102", Message()));

        var times = messages.Sent.Select(s => s.At).Order().ToList();
        Assert.Equal(2, times.Count);
        Assert.True(times[1] - times[0] >= TimeSpan.FromMilliseconds(350), $"{(times[1] - times[0]).TotalMilliseconds} ms apart");
    }

    [Fact]
    public void Left_to_itself_the_gap_is_between_two_and_eleven_seconds()
    {
        for (var i = 0; i < 200; i++)
            Assert.InRange(RelayServer.RandomGap(), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(11));
    }

    private sealed class SlowMessages(Action enter, Action leave) : IMessageSender
    {
        public Channel Channel => Channel.Text;
        public bool IsConfigured => true;

        public async Task<SendOutcome> SendAsync(string address, OutgoingMessage message, CancellationToken cancellation = default)
        {
            enter();
            await Task.Delay(50, cancellation);
            leave();
            return SendOutcome.Sent(null);
        }

        public Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task The_ping_needs_the_key_too_and_says_how_much_is_left()
    {
        var mac = Mac(new StubMessages(), new SendAllowance(perHour: 5, perDay: 20));
        using var http = new HttpClient();

        var anonymous = await http.GetAsync($"http://localhost:{mac.Port}{RelayProtocol.PingPath}");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        await Asker(mac).SendAsync("+14355550101", Message());
        var status = await Asker(mac).PingAsync();

        Assert.True(status.Ok);
        Assert.Equal("1.0.99", status.Version);
        Assert.Equal(4, status.HourLeft);
        Assert.Equal(19, status.DayLeft);
    }

    [Fact]
    public async Task A_request_too_big_or_malformed_is_refused_without_sending()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        foreach (var body in new[] { "not json", """{"to":"+14355550101"}""", $$"""{"to":"+14355550101","text":"{{new string('x', RelayProtocol.LongestText + 1)}}"}""" })
        {
            var (status, _) = await AskAsync(Signed(mac, HttpMethod.Post, RelayProtocol.TextPath, body));
            Assert.Equal(HttpStatusCode.BadRequest, status);
        }

        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task A_mac_that_is_not_there_says_what_to_check()
    {
        var asker = new RelayTextSender(new HttpClient(),
            new MacRelaySettings { Address = $"http://localhost:{FreePort()}", Key = Key });

        var outcome = await asker.SendAsync("+14355550101", Message());

        // Nothing answered the connection, so nothing can have been sent.
        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("could not reach your Mac", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Tailscale", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, outcome.Error!, StringComparison.Ordinal);
    }

    /// <summary>A Mac that took the request and then went quiet, or whose answer was cut off.</summary>
    private sealed class Lost(Exception failure) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(failure);
    }

    public static TheoryData<Exception> LostAfterArriving => new()
    {
        new TaskCanceledException("timed out"),
        new HttpRequestException(HttpRequestError.ResponseEnded, "the Mac hung up"),
    };

    [Theory]
    [MemberData(nameof(LostAfterArriving))]
    public async Task A_mac_that_goes_quiet_after_taking_the_request_may_have_sent_it(Exception lost)
    {
        var outcome = await new RelayTextSender(new HttpClient(new Lost(lost)),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("before sending to this person again", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Messages_on_the_mac_not_answering_is_may_have_gone_not_failed()
    {
        var messages = new StubMessages
        {
            Refuse = SendOutcome.Unknown("Messages didn't answer within a minute.")
                with { Reason = MessagesReasons.NoAnswer, StopsRoute = true },
        };
        var mac = Mac(messages);

        var outcome = await Asker(mac).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("may or may not have gone", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task Nothing_is_sent_before_the_mac_has_been_set_up()
    {
        var outcome = await new RelayTextSender(new HttpClient(), new MacRelaySettings())
            .SendAsync("+14355550101", Message());

        Assert.Contains("does not know where your Mac is", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task The_test_button_sends_through_the_mac_to_the_users_own_number()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var check = await Asker(mac).TestAsync("+14355550164");

        Assert.True(check.Ok);
        Assert.Equal("+14355550164", Assert.Single(messages.Sent).To);
    }

    // --- the key stays off the wire, and requests cannot be played back ----------------

    [Fact]
    public async Task The_key_itself_never_goes_on_the_wire()
    {
        var recorder = new Recorder();
        await new RelayTextSender(new HttpClient(recorder), new MacRelaySettings { Address = "office-mac", Key = Key })
            .SendAsync("+14355550101", Message());

        var wire = recorder.Wire!;
        Assert.DoesNotContain(Key, wire, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(RelayKey.Normalise(Key), wire, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Authorization", wire, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_request_played_back_a_second_time_is_refused()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        var nonce = RelaySignature.NewNonce();
        var at = DateTimeOffset.UtcNow;

        var (first, _) = await AskAsync(SignedText(mac, at: at, nonce: nonce));
        var (again, answer) = await AskAsync(SignedText(mac, at: at, nonce: nonce));

        Assert.Equal(HttpStatusCode.OK, first);
        Assert.Equal(HttpStatusCode.Unauthorized, again);
        Assert.Equal(RelayReasons.Replay, answer!.Reason);
        Assert.Single(messages.Sent);
    }

    [Fact]
    public async Task A_request_played_back_after_the_mac_restarts_is_refused()
    {
        // The one-time numbers the Mac has seen are forgotten when it restarts, and a
        // request stays fresh enough for a minute and a half — so a copy played back
        // to a relay that restarted in that time would otherwise be sent again.
        var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
        var messages = new StubMessages();
        var before = Mac(messages, clock: clock);
        var nonce = RelaySignature.NewNonce();
        var at = clock.Now;

        var (first, _) = await AskAsync(SignedText(before, at: at, nonce: nonce));
        Assert.Equal(HttpStatusCode.OK, first);
        await before.DisposeAsync();
        _servers.Remove(before);

        clock.Now += TimeSpan.FromSeconds(20);
        var after = Mac(messages, clock: clock);
        var (again, answer) = await AskAsync(SignedText(after, at: at, nonce: nonce));

        Assert.Equal(HttpStatusCode.Unauthorized, again);
        Assert.Equal(RelayReasons.BeforeStart, answer!.Reason);
        Assert.Single(messages.Sent);

        // A request signed since it started goes as usual.
        Assert.Equal(SendStatus.Sent, (await Asker(after, clock: clock).SendAsync("+14355550101", Message())).Status);
    }

    [Fact]
    public async Task A_request_from_before_the_mac_started_is_a_failure_that_is_safe_to_retry()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
        var messages = new StubMessages();
        var mac = Mac(messages, clock: clock);
        var behind = new Clock(clock.Now.AddSeconds(-30));

        var outcome = await Asker(mac, clock: behind).SendAsync("+14355550101", Message());

        // Signed by the Mac, so it can be believed: nothing went.
        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.False(outcome.StopsRoute);
        Assert.Contains("only just started", outcome.Error!, StringComparison.Ordinal);
        Assert.Empty(messages.Sent);
    }

    [Theory]
    [InlineData(-5)]
    [InlineData(5)]
    public async Task A_request_signed_minutes_away_from_now_is_refused(int minutes)
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var (status, answer) = await AskAsync(SignedText(mac, at: DateTimeOffset.UtcNow.AddMinutes(minutes)));

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(RelayReasons.Clock, answer!.Reason);
        Assert.Empty(messages.Sent);
    }

    [Fact]
    public async Task A_clock_that_is_wrong_says_so_in_words()
    {
        var clock = new Clock(DateTimeOffset.UtcNow.AddMinutes(10));
        var mac = Mac(new StubMessages());

        var outcome = await Asker(mac, clock: clock).SendAsync("+14355550101", Message());

        Assert.Contains("clock", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task Changing_the_text_after_it_was_signed_is_caught()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        var request = SignedText(mac);
        request.Content = new StringContent("""{"to":"+14355550199","text":"Something else"}""", Encoding.UTF8, "application/json");

        var (status, answer) = await AskAsync(request);

        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Equal(RelayReasons.WrongKey, answer!.Reason);
        Assert.Empty(messages.Sent);
    }

    // --- answers have to come from the Mac --------------------------------------------

    /// <summary>Something that is not the Mac — a wrong address, or somebody pretending —
    /// answering as if the text had gone.</summary>
    private sealed class Recorder(HttpStatusCode status = HttpStatusCode.OK, RelayAnswer? answer = null, string? signature = null) : HttpMessageHandler
    {
        public Uri? Asked { get; private set; }
        public string? Wire { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Asked = request.RequestUri;
            Wire = request.ToString() + (request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            var response = new HttpResponseMessage(status) { Content = JsonContent.Create(answer ?? new RelayAnswer { Sent = true }) };
            if (signature is not null)
            {
                response.Headers.Add(RelaySignature.TimeHeader, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                response.Headers.Add(RelaySignature.SignatureHeader, signature);
            }
            return response;
        }
    }

    [Fact]
    public async Task An_unsigned_answer_saying_it_was_sent_is_not_believed()
    {
        var outcome = await new RelayTextSender(new HttpClient(new Recorder()),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("could not prove it was your Mac", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_wrongly_signed_answer_saying_it_was_sent_is_not_believed()
    {
        var forged = RelaySignature.ForAnswer("SOME-OTHER-KEY", 200, 0, RelaySignature.NewNonce(), []);
        var outcome = await new RelayTextSender(new HttpClient(new Recorder(signature: forged)),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("could not prove it was your Mac", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_mac_from_before_signing_is_told_apart_from_a_wrong_key()
    {
        var old = new Recorder(HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.WrongKey });
        var outcome = await new RelayTextSender(new HttpClient(old),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Contains("older Yours Truly", outcome.Error!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, RelayReasons.Busy)]
    [InlineData(HttpStatusCode.Unauthorized, RelayReasons.WrongKey)]
    [InlineData(HttpStatusCode.TooManyRequests, RelayReasons.LockedOut)]
    [InlineData(HttpStatusCode.Forbidden, RelayReasons.NotPrivate)]
    [InlineData(HttpStatusCode.BadRequest, RelayReasons.BadRequest)]
    public async Task An_unsigned_refusal_is_never_taken_as_nothing_sent(HttpStatusCode status, string reason)
    {
        // Something between here and the Mac could pass the request on, let the Mac send
        // it, and answer with a refusal of its own. Only a signed answer says nothing went.
        var outcome = await new RelayTextSender(new HttpClient(new Recorder(status, new RelayAnswer { Reason = reason }, signature: "00")),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("The Mac's answer couldn't be checked", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("+14355550101 may or may not have gone", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Look in Messages on the Mac", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("nothing was sent", outcome.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_signed_replay_refusal_does_not_claim_nothing_went()
    {
        // The Mac had already seen this request, so the first copy of it may have sent the text.
        var outcome = await new RelayTextSender(new HttpClient(new SignedAnswer(HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.Replay })),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.DoesNotContain("sent nothing", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Look in Messages on the Mac", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_signed_busy_answer_is_believed_to_mean_nothing_went()
    {
        var outcome = await new RelayTextSender(new HttpClient(new SignedAnswer(HttpStatusCode.ServiceUnavailable, new RelayAnswer { Reason = RelayReasons.Busy })),
            new MacRelaySettings { Address = "office-mac", Key = Key }).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("nothing was sent", outcome.Error!, StringComparison.Ordinal);
    }

    /// <summary>Answers the way the Mac does once it has accepted a request: signed with
    /// the key, over the request's own one-time number.</summary>
    private sealed class SignedAnswer(HttpStatusCode status, RelayAnswer answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var nonce = request.Headers.GetValues(RelaySignature.NonceHeader).Single();
            var bytes = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(answer);
            var time = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var response = new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes) };
            response.Headers.Add(RelaySignature.TimeHeader, time.ToString(CultureInfo.InvariantCulture));
            response.Headers.Add(RelaySignature.SignatureHeader, RelaySignature.ForAnswer(Key, (int)status, time, nonce, bytes));
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task The_mac_signs_no_answer_to_a_request_whose_signature_it_did_not_accept()
    {
        var mac = Mac(new StubMessages());
        using var http = new HttpClient();

        // A wrong key, and a right one tampered with: both carry a one-time number that a
        // man in the middle would like a signed refusal for.
        var wrong = SignedText(mac, key: "WRONG-WRONG-WRONG-WRONG-WRONG");
        var tampered = SignedText(mac);
        tampered.Content = new StringContent("""{"to":"+14355550199","text":"Something else"}""", Encoding.UTF8, "application/json");

        foreach (var request in new[] { wrong, tampered })
        {
            using var response = await http.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.False(response.Headers.Contains(RelaySignature.SignatureHeader));
        }

        // Locked out now, and that refusal comes before the signature is checked too.
        for (var i = 0; i < RelayServer.WrongKeysAllowed; i++)
            (await http.SendAsync(SignedText(mac, key: "WRONG"))).Dispose();
        using var locked = await http.SendAsync(SignedText(mac));
        Assert.Equal(HttpStatusCode.TooManyRequests, locked.StatusCode);
        Assert.False(locked.Headers.Contains(RelaySignature.SignatureHeader));
    }

    [Fact]
    public async Task The_mac_signs_its_answer_to_a_request_it_did_accept()
    {
        var mac = Mac(new StubMessages());
        using var http = new HttpClient();

        using var sent = await http.SendAsync(SignedText(mac));
        using var skewed = await http.SendAsync(SignedText(mac, at: DateTimeOffset.UtcNow.AddMinutes(10)));

        Assert.True(sent.Headers.Contains(RelaySignature.SignatureHeader));
        Assert.True(skewed.Headers.Contains(RelaySignature.SignatureHeader));
    }

    // --- what cannot lock anybody out -------------------------------------------------

    [Fact]
    public async Task A_computer_sending_the_key_the_old_way_is_told_to_update_and_never_counted()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        using var http = new HttpClient();

        for (var i = 0; i < RelayServer.WrongKeysAllowed + 2; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"http://localhost:{mac.Port}{RelayProtocol.TextPath}")
            {
                Content = JsonContent.Create(new RelayTextRequest("+14355550101", "Hello")),
            };
            request.Headers.Authorization = new("Bearer", i == 0 ? Key : "WRONG");
            using var response = await http.SendAsync(request);
            var answer = await response.Content.ReadFromJsonAsync<RelayAnswer>();

            Assert.Equal(RelayReasons.Update, answer!.Reason);
            Assert.Equal(false, answer.Sent);
            Assert.Equal("Update Yours Truly on this computer to keep texting through the Mac.", answer.Error);
        }

        Assert.Empty(messages.Sent);
        Assert.Equal(SendStatus.Sent, (await Asker(mac).SendAsync("+14355550101", Message())).Status);
    }

    [Fact]
    public async Task Requests_with_no_key_at_all_do_not_count_towards_a_lockout()
    {
        var mac = Mac(new StubMessages());
        using var http = new HttpClient();

        for (var i = 0; i < RelayServer.WrongKeysAllowed * 3; i++)
            await http.PostAsync($"http://localhost:{mac.Port}{RelayProtocol.TextPath}",
                JsonContent.Create(new RelayTextRequest("+14355550101", "Hello")));

        Assert.Equal(SendStatus.Sent, (await Asker(mac).SendAsync("+14355550101", Message())).Status);
    }

    [Theory]
    [InlineData("Origin", "https://example.com")]
    [InlineData("Sec-Fetch-Mode", "no-cors")]
    [InlineData("Referer", "https://example.com/page")]
    public async Task A_web_page_is_refused_before_anything_is_counted(string header, string value)
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        for (var i = 0; i < RelayServer.WrongKeysAllowed + 2; i++)
        {
            var request = SignedText(mac, key: i == 0 ? Key : "WRONG");
            request.Headers.TryAddWithoutValidation(header, value);
            var (status, _) = await AskAsync(request);
            Assert.Equal(HttpStatusCode.Forbidden, status);
        }

        Assert.Empty(messages.Sent);
        Assert.Equal(SendStatus.Sent, (await Asker(mac).SendAsync("+14355550101", Message())).Status);
    }

    [Fact]
    public async Task A_post_that_is_not_json_is_refused_like_a_web_page()
    {
        var messages = new StubMessages();
        var mac = Mac(messages);

        var (status, _) = await AskAsync(Signed(mac, HttpMethod.Post, RelayProtocol.TextPath,
            """{"to":"+14355550101","text":"Hello"}""", contentType: "text/plain"));

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Empty(messages.Sent);
    }

    [Theory]
    [InlineData("X-Forwarded-For", "203.0.113.9")]
    [InlineData("Forwarded", "for=203.0.113.9")]
    [InlineData("X-Real-IP", "203.0.113.9")]
    [InlineData("CF-Connecting-IP", "203.0.113.9")]
    [InlineData("Tailscale-Funnel-Request", "?1")]
    [InlineData("Tailscale-User-Login", "someone@example.com")]
    public async Task A_request_that_came_through_a_tunnel_to_this_mac_is_refused(string header, string value)
    {
        var messages = new StubMessages();
        var mac = Mac(messages);
        var request = SignedText(mac);
        request.Headers.TryAddWithoutValidation(header, value);

        var (status, answer) = await AskAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(RelayReasons.NotPrivate, answer!.Reason);
        Assert.Empty(messages.Sent);
    }

    // --- the allowance survives a restart ---------------------------------------------

    [Fact]
    public void The_allowance_is_remembered_across_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yourstruly-allowance-{Guid.NewGuid():N}", "relay-allowance.txt");
        try
        {
            var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
            var before = new SendAllowance(perHour: 100, perDay: 2, clock, file);
            Assert.True(before.TryTake(out _, out _));
            Assert.True(before.TryTake(out _, out _));

            var after = new SendAllowance(perHour: 100, perDay: 2, clock, file);
            Assert.False(after.TryTake(out var reason, out _));
            Assert.Equal(RelayReasons.Day, reason);
            Assert.Equal(2, after.SentToday);

            clock.Now += TimeSpan.FromDays(1);
            Assert.True(new SendAllowance(perHour: 100, perDay: 2, clock, file).TryTake(out _, out _));

            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
        finally
        {
            try { Directory.Delete(Path.GetDirectoryName(file)!, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void A_damaged_allowance_file_does_not_stop_the_relay_starting()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yourstruly-allowance-{Guid.NewGuid():N}.txt");
        try
        {
            var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
            var good = clock.Now.AddMinutes(-5).ToUnixTimeMilliseconds();
            File.WriteAllLines(file,
            [
                "99999999999999999",       // past the year 9999
                long.MaxValue.ToString(CultureInfo.InvariantCulture),
                "-62135596800001",          // before the year 1, once it has a sign
                "garbage",
                good.ToString(CultureInfo.InvariantCulture),
            ]);

            var allowance = new SendAllowance(perHour: 100, perDay: 10, clock, file);

            Assert.Equal((9, 9), allowance.Remaining);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void The_allowance_file_holds_times_and_nothing_else()
    {
        var file = Path.Combine(Path.GetTempPath(), $"yourstruly-allowance-{Guid.NewGuid():N}.txt");
        try
        {
            new SendAllowance(file: file).TryTake(out _, out _);
            Assert.Matches(@"^\d+$", File.ReadAllText(file).Trim());
        }
        finally
        {
            File.Delete(file);
        }
    }

    // --- the address as people type it ----------------------------------------------

    [Theory]
    [InlineData("http://office-mac:47474", "http://office-mac:47474/yours-truly/text")]
    [InlineData("office-mac", "http://office-mac:47474/yours-truly/text")]
    [InlineData("  office-mac:5000/ ", "http://office-mac:5000/yours-truly/text")]
    [InlineData("100.84.1.5", "http://100.84.1.5:47474/yours-truly/text")]
    [InlineData("http://[fd7a:115c:a1e0::1]:47474", "http://[fd7a:115c:a1e0::1]:47474/yours-truly/text")]
    public async Task The_address_is_taken_the_way_people_paste_it(string typed, string expected)
    {
        var recorder = new Recorder();
        await new RelayTextSender(new HttpClient(recorder), new MacRelaySettings { Address = typed, Key = Key })
            .SendAsync("+14355550101", Message());

        Assert.Equal(expected, recorder.Asked!.ToString());
    }

    [Fact]
    public void It_sends_from_the_users_own_number_so_it_is_paced()
    {
        Assert.True(TextTransport.MacRelay.NeedsPacing());
    }

    // --- the pieces --------------------------------------------------------------------

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("::1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.9", true)]
    [InlineData("172.32.0.9", false)]
    [InlineData("192.168.1.20", true)]
    [InlineData("100.84.224.121", false)]  // Tailscale's range, but also a carrier's: see IsNearby
    [InlineData("fd7a:115c:a1e0::1", true)] // Tailscale, IPv6, and unique-local besides
    [InlineData("fe80::1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2001:4860:4860::8888", false)]
    [InlineData("::ffff:192.168.1.20", true)]
    [InlineData("::ffff:8.8.8.8", false)]
    public void Only_this_network_is_private(string address, bool expected)
    {
        Assert.Equal(expected, NetworkScope.IsPrivate(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("100.84.224.121", true)]
    [InlineData("100.64.0.1", true)]
    [InlineData("100.128.0.1", false)]     // just past Tailscale's range
    [InlineData("fd7a:115c:a1e0::1", true)]
    [InlineData("fd7a:115c:a1e1::1", false)]
    [InlineData("192.168.1.20", false)]
    public void Tailscale_has_its_own_ranges(string address, bool expected)
    {
        Assert.Equal(expected, NetworkScope.IsTailscale(IPAddress.Parse(address)));
    }

    [Theory]
    [InlineData("100.84.224.121", "100.101.5.6", true)]   // arrived on the Mac's Tailscale address
    [InlineData("100.84.224.121", "192.168.1.5", false)]  // the same range, but not through Tailscale
    [InlineData("192.168.1.20", "192.168.1.5", true)]
    [InlineData("127.0.0.1", "127.0.0.1", true)]
    [InlineData("8.8.8.8", "192.168.1.5", false)]
    [InlineData("2001:4860:4860::8888", "fe80::1", false)]
    public void Who_counts_as_nearby(string remote, string local, bool expected)
    {
        Assert.Equal(expected, NetworkScope.IsNearby(IPAddress.Parse(remote), IPAddress.Parse(local)));
    }

    [Theory]
    [InlineData("2601:681:4100:12a0::5", "2601:681:4100:12a0:abcd::9", 64, true)]
    [InlineData("2601:681:4100:12a0::5", "2601:681:4100:12a1::5", 64, false)]
    [InlineData("144.38.10.7", "144.38.10.200", 24, true)]
    [InlineData("144.38.11.7", "144.38.10.200", 24, false)]
    [InlineData("144.38.10.7", "144.38.10.200", 30, false)]
    [InlineData("::ffff:144.38.10.7", "144.38.10.200", 24, true)]
    [InlineData("144.38.10.7", "2601:681:4100:12a0::5", 24, false)]
    public void Same_subnet_compares_the_prefix(string from, string mine, int prefix, bool expected)
    {
        Assert.Equal(expected, NetworkScope.SameSubnet(IPAddress.Parse(from), IPAddress.Parse(mine), prefix));
    }

    [Fact]
    public void An_ipv6_computer_is_counted_by_its_network_not_each_address_it_makes_up()
    {
        Assert.Equal(
            NetworkScope.Who(IPAddress.Parse("2601:681:4100:12a0::5")),
            NetworkScope.Who(IPAddress.Parse("2601:681:4100:12a0:dead:beef:1:2")));
        Assert.NotEqual(
            NetworkScope.Who(IPAddress.Parse("2601:681:4100:12a0::5")),
            NetworkScope.Who(IPAddress.Parse("2601:681:4100:12a1::5")));
        Assert.Equal("192.168.1.20", NetworkScope.Who(IPAddress.Parse("::ffff:192.168.1.20")));
    }

    [Theory]
    [InlineData("fe80::1c2b:3d4e:5f60:7a8b%4", "fe80::9a8b:7c6d:5e4f:3a2b%4")] // link-local: every device shares fe80::/64
    [InlineData("fe80::1%4", "fe80::1%5")]                                      // the same address on another link
    [InlineData("fd12:3456:789a:1::5", "fd12:3456:789a:1::6")]                      // unique-local, one home network
    [InlineData("fd7a:115c:a1e0::1", "fd7a:115c:a1e0::2")]                          // Tailscale: one /48 for a whole tailnet
    public void Neighbours_on_a_shared_local_prefix_are_counted_one_by_one(string one, string other)
    {
        // Otherwise one computer with a wrong key locks out everyone reaching the Mac by
        // its .local name, or every other computer on the tailnet.
        Assert.NotEqual(NetworkScope.Who(IPAddress.Parse(one)), NetworkScope.Who(IPAddress.Parse(other)));
        Assert.Equal(NetworkScope.Who(IPAddress.Parse(one)), NetworkScope.Who(IPAddress.Parse(one)));
    }

    [Fact]
    public void A_new_key_is_readable_and_never_the_same_twice()
    {
        var key = RelayKey.New();

        Assert.Matches("^[A-Z2-9]{5}(-[A-Z2-9]{5}){4}$", key);
        Assert.DoesNotContain(key, c => c is '0' or 'O' or '1' or 'I' or 'L');
        Assert.NotEqual(key, RelayKey.New());
    }

    [Fact]
    public void An_empty_key_matches_nothing_not_even_another_empty_one()
    {
        Assert.False(RelayKey.Matches("", ""));
        Assert.False(RelayKey.Matches(null, "  "));
        Assert.Throws<ArgumentException>(() => new RelayServer("", new StubMessages()));
    }

    [Fact]
    public void The_daily_allowance_is_counted_over_a_rolling_day()
    {
        var clock = new Clock(new DateTimeOffset(2026, 11, 6, 9, 0, 0, TimeSpan.Zero));
        var allowance = new SendAllowance(perHour: 100, perDay: 3, clock: clock);

        for (var i = 0; i < 3; i++) Assert.True(allowance.TryTake(out _, out _));
        Assert.False(allowance.TryTake(out var reason, out var limit));
        Assert.Equal((RelayReasons.Day, 3), (reason, limit));

        clock.Now += TimeSpan.FromDays(1);
        Assert.True(allowance.TryTake(out _, out _));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var server in _servers) await server.DisposeAsync();
    }
}
