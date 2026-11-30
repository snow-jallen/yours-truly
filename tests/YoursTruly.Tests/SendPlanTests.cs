using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class SendPlanTests
{
    private static Recipient Person(string last, ChannelSet channels, string? email = "x@example.com",
        string? phone = "+14355550111") =>
        new(Guid.NewGuid(), last, "Ann", $"{last}, Ann", null, null, null, channels, email, phone, true);

    private static IEnumerable<Recipient> Many(int n, Channel channel) =>
        Enumerable.Range(0, n).Select(i => Person($"P{i}", ChannelSet.Of(channel)));

    private static readonly SendConditions Ready = new()
    {
        HasBody = true, HasSubject = true, HasSignature = true,
        SetUp = new HashSet<Channel> { Channel.Email, Channel.Text, Channel.Voice },
    };

    private static SendPlan Plan(IEnumerable<Recipient> people, SendConditions? c = null, Channel? via = null) =>
        SendPlan.For(Audience.Summarise(people, via), c ?? Ready);

    [Fact]
    public void A_ready_send_has_nothing_in_its_way()
    {
        var plan = Plan(Many(3, Channel.Email));
        Assert.True(plan.CanSend);
        Assert.Empty(plan.Problems);
        Assert.Equal("Send to 3 people", plan.SendLabel);
        Assert.False(plan.NeedsConfirmation);
    }

    [Fact]
    public void No_signature_stops_the_send_and_says_why()
    {
        var plan = Plan(Many(1, Channel.Email), Ready with { HasSignature = false });
        Assert.False(plan.CanSend);
        Assert.Contains(plan.Problems, p => p.StartsWith("Add a signature on the Setup screen first", StringComparison.Ordinal));
    }

    [Fact]
    public void An_empty_message_and_nobody_ticked_are_both_said()
    {
        var plan = Plan([], Ready with { HasBody = false });
        Assert.Contains("Write the message first.", plan.Problems);
        Assert.Contains("Tick at least one person to send to.", plan.Problems);
    }

    [Fact]
    public void A_channel_not_set_up_blocks_and_points_at_one_that_is()
    {
        var plan = Plan(Many(310, Channel.Email), Ready with
        {
            NotSetUp = [(Channel.Email, 310)],
            SetUp = new HashSet<Channel> { Channel.Text },
        });

        Assert.False(plan.CanSend);
        Assert.Contains("Email isn’t set up yet, and 310 of these go by email. Set it up on the Setup screen, or choose “Everyone by text”.",
            plan.Problems);
    }

    [Fact]
    public void A_list_nobody_has_chosen_a_channel_for_says_what_to_do()
    {
        var plan = Plan(Enumerable.Range(0, 427).Select(i => Person($"P{i}", ChannelSet.None)));
        var problem = Assert.Single(plan.Problems);
        Assert.StartsWith("None of the 427 ticked people has a way to hear from you chosen yet.", problem, StringComparison.Ordinal);
        Assert.Contains("Choose how these people hear from you", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void No_subject_on_emails_is_a_warning_not_a_block()
    {
        var plan = Plan(Many(310, Channel.Email), Ready with { HasSubject = false });
        Assert.True(plan.CanSend);
        Assert.Contains("310 emails will go out with no subject line", Assert.Single(plan.Warnings), StringComparison.Ordinal);

        Assert.Empty(Plan(Many(3, Channel.Text), Ready with { HasSubject = false }).Warnings);
    }

    [Fact]
    public void Texts_from_your_own_phone_cost_nothing()
    {
        var own = Plan(Many(117, Channel.Text), Ready with { TextsCharged = false });
        Assert.Equal("$0.00", own.CostTotal);
        Assert.Contains("Texts go from your own phone — Yours Truly adds no charge.", own.CostLine, StringComparison.Ordinal);

        var twilio = Plan(Many(100, Channel.Text), Ready with { TextsCharged = true, TextsPaced = false });
        Assert.Equal("$0.79", twilio.CostTotal);
        Assert.Contains("100 texts at $0.0079 each.", twilio.CostLine, StringComparison.Ordinal);

        var long_ = Plan(Many(100, Channel.Text), Ready with { TextsCharged = true, TextParts = 2 });
        Assert.Equal("$1.58", long_.CostTotal);
    }

    [Fact]
    public void Calls_always_cost()
    {
        var plan = Plan(Many(10, Channel.Voice), Ready with { TextsCharged = false });
        Assert.Equal("$0.14", plan.CostTotal);
        Assert.Contains("10 calls at about $0.014 each.", plan.CostLine, StringComparison.Ordinal);
    }

    [Fact]
    public void The_pace_line_is_only_there_when_texts_wait()
    {
        Assert.Contains("2 to 11 seconds apart", Plan(Many(5, Channel.Text)).PaceLine, StringComparison.Ordinal);
        Assert.Equal("", Plan(Many(5, Channel.Text), Ready with { TextsPaced = false }).PaceLine);
    }

    [Fact]
    public void More_texts_than_the_mac_will_send_today_is_warned_about()
    {
        var plan = Plan(Many(150, Channel.Text), Ready with { TextsLeftToday = 117 });
        Assert.True(plan.CanSend);
        Assert.StartsWith("Your Mac will only send 117 more texts today, and this send has 150.",
            Assert.Single(plan.Warnings), StringComparison.Ordinal);

        var fits = Plan(Many(20, Channel.Text), Ready with { TextsLeftToday = 117 });
        Assert.Empty(fits.Warnings);
        Assert.Contains("Your Mac will send 117 more today.", fits.PaceLine, StringComparison.Ordinal);
    }

    [Fact]
    public void Unreachable_people_are_named_the_way_people_say_them()
    {
        var people = new[]
        {
            Person("Smith", ChannelSet.Of(Channel.Email), email: null) with { FirstName = "Ann" },
            Person("Smith", ChannelSet.Of(Channel.Email), email: null) with { FirstName = "Bob" },
            Person("Jones", ChannelSet.Of(Channel.Email)),
        };

        var line = Plan(people).UnreachableLine;
        Assert.Contains("2 selected people have no way to receive this — Ann Smith, Bob Smith.", line, StringComparison.Ordinal);
    }

    [Fact]
    public void A_big_send_asks_first_and_says_what_it_will_do()
    {
        var people = Many(310, Channel.Email).Concat(Many(117, Channel.Text))
            .Concat(Enumerable.Range(0, 6).Select(i => Person($"N{i}", ChannelSet.None)));
        var plan = Plan(people);

        Assert.True(plan.NeedsConfirmation);
        Assert.Equal("Send this to 427 people?", plan.ConfirmTitle);
        Assert.StartsWith("310 emails and 117 texts — about 13 minutes; keep Yours Truly open", plan.ConfirmDetail, StringComparison.Ordinal);
        Assert.Contains("6 people can’t be reached and will be left out.", plan.ConfirmDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void Ten_people_or_fewer_go_without_asking()
    {
        Assert.False(Plan(Many(10, Channel.Email)).NeedsConfirmation);
        Assert.True(Plan(Many(11, Channel.Email)).NeedsConfirmation);
    }

    [Fact]
    public void The_confirmation_carries_the_gmail_warning_when_over()
    {
        var quota = new GmailQuota(500, "a free Gmail account").After(450, 100);
        var plan = Plan(Many(100, Channel.Email), Ready with { Quota = quota });
        Assert.Contains("more email than Gmail allows in a day", plan.ConfirmDetail, StringComparison.Ordinal);
        Assert.Contains("room for 50 more", plan.ConfirmDetail, StringComparison.Ordinal);
    }

    [Fact]
    public void Results_count_messages_and_people_separately_and_say_how_it_went()
    {
        var good = SendResult.Finished(new SendTally(140, 120, 120, 0, 0, 0));
        Assert.Equal(("Sent 140 messages to 120 people.", Tone.Good), good);

        var mixed = SendResult.Finished(new SendTally(140, 120, 126, 4, 2, 0));
        Assert.Equal("Sent 140 messages to 120 people. 4 didn’t go and 2 were left out — see who on Sent messages.", mixed.Line);
        Assert.Equal(Tone.Warn, mixed.Tone);

        Assert.Equal(Tone.Crit, SendResult.Finished(new SendTally(0, 0, 5, 5, 0, 0)).Tone);
    }

    [Fact]
    public void A_stopped_send_says_who_has_it_and_how_to_finish()
    {
        var (line, tone) = SendResult.Stopped(new SendTally(112, 112, 427, 0, 315, 0));
        Assert.Equal("Stopped. 112 people have it; 315 haven’t been sent anything. Use “Send to the rest” on Sent messages to finish.", line);
        Assert.Equal(Tone.Warn, tone);
    }

    [Fact]
    public void A_send_that_broke_off_never_promises_it_will_not_repeat()
    {
        var (line, tone) = SendResult.BrokeOff(new SendTally(3, 3, 10, 0, 7, 0));
        Assert.DoesNotContain("will not go out twice", line, StringComparison.Ordinal);
        Assert.Contains("Send to the rest", line, StringComparison.Ordinal);
        Assert.Equal(Tone.Crit, tone);
    }
}
