using YoursTruly.Core.Domain;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Mac;

namespace YoursTruly.Tests;

public sealed class MessagesTextSenderTests
{
    private sealed class FakeOsascript(int exitCode = 0, string error = "", bool available = true, Exception? throws = null)
        : IAppleScriptRunner
    {
        public List<(string Script, IReadOnlyList<string> Arguments)> Runs { get; } = [];
        public bool IsAvailable => available;

        public Task<AppleScriptResult> RunAsync(string script, IReadOnlyList<string> arguments, CancellationToken ct)
        {
            Runs.Add((script, arguments));
            if (throws is not null) throw throws;
            return Task.FromResult(new AppleScriptResult(exitCode, "", error));
        }
    }

    private static MessagesTextSender Sender(IAppleScriptRunner runner) =>
        new(runner);

    private static OutgoingMessage Message(string body = "Dinner Friday at 6:30.") => new("", body);

    [Fact]
    public async Task Hands_the_message_to_the_messages_app()
    {
        var osascript = new FakeOsascript();
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Sent, outcome.Status);
        var run = Assert.Single(osascript.Runs);
        Assert.Equal(["+14355550101", "Dinner Friday at 6:30."], run.Arguments);
    }

    [Fact]
    public async Task An_existing_conversation_is_tried_before_starting_a_new_one()
    {
        var osascript = new FakeOsascript();
        await Sender(osascript).SendAsync("+14355550101", Message());

        // Tahoe's ids first, then the older ones, and a new conversation only after all
        // three: on Tahoe a new-conversation send is what came back Not Delivered.
        var script = Assert.Single(osascript.Runs).Script;
        var tahoe = script.IndexOf("\"any;-;\"", StringComparison.Ordinal);
        var older = script.IndexOf("\"iMessage;-;\"", StringComparison.Ordinal);
        var fresh = script.IndexOf("participant phoneNumber", StringComparison.Ordinal);
        Assert.True(tahoe >= 0 && older > tahoe && fresh > older, script);
    }

    [Theory]
    [InlineData("Relief Society's dinner is \"on\" Friday")]
    [InlineData("Line one\nLine two \\ backslash")]
    [InlineData("Ends with a quote \"")]
    public async Task Punctuation_that_would_break_a_script_is_passed_as_an_argument_instead(string body)
    {
        var osascript = new FakeOsascript();
        await Sender(osascript).SendAsync("+14355550101", Message(body));

        // The text never enters the AppleScript source, so there is nothing to escape
        // and no way for an apostrophe to end a string and change the program.
        var run = Assert.Single(osascript.Runs);
        Assert.Equal(body, run.Arguments[1]);
        Assert.DoesNotContain(body, run.Script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Off_a_mac_it_says_so_and_points_at_the_alternative()
    {
        var outcome = await Sender(new FakeOsascript(available: false)).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("only works on a Mac", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Yours Truly on a Mac", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("BlueBubbles", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Android", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Twilio", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task It_leaves_the_pacing_to_the_route_and_adds_no_pause_of_its_own()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 3; i++)
            await Sender(new FakeOsascript()).SendAsync("+14355550101", Message());

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), $"{watch.Elapsed}");
    }

    [Fact]
    public async Task Whatever_osascript_said_stays_off_the_screen()
    {
        var osascript = new FakeOsascript(1, "execution error: Messages got an error: Can't get chat id \"any;-;+14355550101\". (-1728)");
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("Messages refused to send", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("-1728", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("execution error", outcome.Error!, StringComparison.Ordinal);
        Assert.Equal(MessagesReasons.Refused, outcome.Reason);
    }

    [Fact]
    public async Task Messages_that_never_answers_is_reported_honestly_and_stops_the_route()
    {
        var osascript = new FakeOsascript(throws: new TimeoutException());
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        // It may have gone: Messages got the request before it stopped answering.
        Assert.Equal(SendStatus.Unknown, outcome.Status);
        Assert.Contains("didn't answer within a minute", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("may or may not have gone", outcome.Error!, StringComparison.Ordinal);
        Assert.Equal(MessagesReasons.NoAnswer, outcome.Reason);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task A_failure_to_run_osascript_at_all_does_not_show_its_message()
    {
        var osascript = new FakeOsascript(throws: new InvalidOperationException("/usr/bin/osascript: No such file (errno 2)"));
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.DoesNotContain("errno", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("/usr/bin", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cancelling_a_send_is_not_recorded_as_a_failure()
    {
        var osascript = new FakeOsascript(throws: new OperationCanceledException());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Sender(osascript).SendAsync("+14355550101", Message(), cancelled.Token));
    }

    [Fact]
    public void The_real_runner_gives_messages_a_minute_and_no_more()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), new AppleScriptRunner().Limit);
    }

    [Fact]
    public async Task A_number_that_cannot_be_dialled_never_reaches_messages()
    {
        var osascript = new FakeOsascript();
        var outcome = await Sender(osascript).SendAsync("555-0144", Message());

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Empty(osascript.Runs);
    }

    [Fact]
    public async Task The_first_failure_most_people_hit_explains_the_permission()
    {
        var osascript = new FakeOsascript(1, "execution error: Not authorized to send Apple events to Messages. (-1743)");
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.Contains("Privacy & Security", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("Automation", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("-1743", outcome.Error!, StringComparison.Ordinal);
        Assert.Equal(MessagesReasons.NotAllowed, outcome.Reason);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task Messages_being_closed_is_reported_as_messages_being_closed()
    {
        var osascript = new FakeOsascript(1, "Application isn't running. (-600)");
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.Contains("Messages app is not running", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_number_messages_will_not_take_points_at_text_message_forwarding()
    {
        var osascript = new FakeOsascript(1, "Invalid handle");
        var outcome = await Sender(osascript).SendAsync("+14355550101", Message());

        Assert.Contains("Text Message Forwarding", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_test_button_sends_through_messages_to_the_users_own_number()
    {
        var osascript = new FakeOsascript();
        var check = await Sender(osascript).TestAsync("+14355550164");

        Assert.True(check.Ok);
        Assert.Equal("+14355550164", Assert.Single(osascript.Runs).Arguments[0]);
    }

    [Fact]
    public void It_is_a_text_sender_like_any_other()
    {
        var sender = Sender(new FakeOsascript());
        Assert.Equal(Channel.Text, sender.Channel);
        Assert.True(sender.IsConfigured);
        Assert.False(Sender(new FakeOsascript(available: false)).IsConfigured);
    }
}
