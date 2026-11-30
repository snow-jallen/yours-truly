namespace YoursTruly.Core.Domain;

/// <summary>What a send costs where it costs anything. Twilio's published US prices:
/// a text is billed per 160-character part, and a short call is about a minute.
/// E-mail is free, and so is a text that goes from the user's own phone.</summary>
public static class Prices
{
    public const decimal TextPart = 0.0079m;
    public const decimal Call = 0.014m;
}

/// <summary>How a line on screen should be coloured: what it says about the outcome,
/// not which brush — the view picks the brush.</summary>
public enum Tone { Plain, Good, Warn, Crit }

/// <summary>Everything about the settings and the message that decides whether a send
/// can go and what it will do, gathered once by the screen so the deciding can happen
/// here, where it is tested, rather than in the screen.</summary>
public sealed record SendConditions
{
    public bool HasBody { get; init; }
    public bool HasSubject { get; init; }
    public bool HasSignature { get; init; }

    /// <summary>The route cannot work on this computer at all, in a sentence — a Mac
    /// route chosen on Windows. Null when it can.</summary>
    public string? Blocked { get; init; }

    /// <summary>Channels this send needs that are not set up, and how many messages
    /// would have gone each way.</summary>
    public IReadOnlyList<(Channel Channel, int Messages)> NotSetUp { get; init; } = [];

    /// <summary>Channels that are set up, so a channel that is not can point at one
    /// that is.</summary>
    public IReadOnlySet<Channel> SetUp { get; init; } = new HashSet<Channel>();

    /// <summary>True when the text route has to space texts out (the user's own phone).</summary>
    public bool TextsPaced { get; init; } = true;

    /// <summary>True when texts cost money per part — Twilio. False when they go from
    /// the user's own phone, which Yours Truly adds nothing to.</summary>
    public bool TextsCharged { get; init; }

    /// <summary>How many parts each text is billed as.</summary>
    public int TextParts { get; init; } = 1;

    /// <summary>Gmail's limit with this send added, or null when it is not Gmail.</summary>
    public QuotaUse? Quota { get; init; }

    /// <summary>What a Mac texting for this computer will still send today, when it
    /// has said; null when the route is not a Mac or the Mac has not answered.</summary>
    public int? TextsLeftToday { get; init; }
}

/// <summary>What pressing Send would do and whether it can be pressed, worked out in
/// one place so the button, the reasons beside it, the summary above it and the
/// confirmation all agree.</summary>
public sealed record SendPlan(
    AudienceSummary Audience,
    string SendLabel,
    string SelectedLine,
    IReadOnlyList<string> Problems,
    IReadOnlyList<string> Warnings,
    string CostTotal,
    string CostLine,
    string PaceLine,
    string UnreachableLine,
    string ConfirmTitle,
    string ConfirmDetail)
{
    /// <summary>More people than this and Send asks first. Ten is a committee; past it,
    /// a slip of the mouse is a lot of people told something by mistake.</summary>
    public const int ConfirmAbove = 10;

    public bool CanSend => Problems.Count == 0;
    public bool NeedsConfirmation => CanSend && Audience.Chosen > ConfirmAbove;

    public static SendPlan For(AudienceSummary audience, SendConditions c)
    {
        var emails = audience.Count(Channel.Email);
        var texts = audience.Count(Channel.Text);
        var calls = audience.Count(Channel.Voice);

        var problems = new List<string>();
        if (c.Blocked is { Length: > 0 } blocked) problems.Add(blocked);
        foreach (var (channel, messages) in c.NotSetUp) problems.Add(NotSetUp(channel, messages, c.SetUp));
        if (audience.Chosen == 0) problems.Add("Tick at least one person to send to.");
        else if (audience.WillReceive == 0) problems.Add(NobodyReachable(audience));
        if (!c.HasBody) problems.Add("Write the message first.");
        if (!c.HasSignature)
            problems.Add("Add a signature on the Setup screen first — people answer a signed message and ignore one that isn’t.");

        var warnings = new List<string>();
        if (emails > 0 && !c.HasSubject)
            warnings.Add($"{Count(emails, "email")} will go out with no subject line — they’ll look like spam. Add one above.");
        if (TooManyForTheMac(texts, c) is { } mac) warnings.Add(mac);

        var (total, line) = Cost(texts, calls, c);

        return new SendPlan(
            audience,
            SendLabel: audience.WillReceive == 1 ? "Send to 1 person" : $"Send to {audience.WillReceive} people",
            SelectedLine: audience.Messages == audience.WillReceive
                ? $"{audience.Chosen} selected"
                : $"{audience.Chosen} selected — {audience.Messages} messages",
            problems,
            warnings,
            total,
            line,
            Pace(texts, c),
            DescribeUnreachable(audience),
            ConfirmTitle: audience.WillReceive == 1 ? "Send this to 1 person?" : $"Send this to {audience.WillReceive} people?",
            ConfirmDetail: Confirmation(audience, texts, c));
    }

    /// <summary>"Email isn't set up yet, and 310 of these go by email. Set it up on the
    /// Setup screen, or choose 'Everyone by text'."</summary>
    public static string NotSetUp(Channel channel, int messages, IReadOnlySet<Channel> setUp)
    {
        var (name, way) = channel switch
        {
            Channel.Email => ("Email", "by email"),
            Channel.Text => ("Texting", "by text"),
            Channel.Voice => ("Calling", "by phone call"),
            _ => ("That way of sending", "that way"),
        };

        var instead = Channels.Deliverable.FirstOrDefault(other => other != channel && setUp.Contains(other));
        var alternative = instead is Channel.None
            ? "or untick those people."
            : $"or choose “{SendVia.For(instead).Label}”.";

        return $"{name} isn’t set up yet, and {messages} of these {(messages == 1 ? "goes" : "go")} {way}. "
             + $"Set it up on the Setup screen, {alternative}";
    }

    private static string NobodyReachable(AudienceSummary audience)
    {
        var chosen = audience.Chosen;
        var noneChosen = audience.Unreachable.All(u => u.Why.Reason is UnreachableReason.NoChannelChosen);
        if (!noneChosen) return "Nobody ticked can be reached, so there is nothing to send.";

        var who = chosen == 1 ? "The 1 ticked person has" : $"None of the {chosen} ticked people has";
        return $"{who} a way to hear from you chosen yet. Use “Choose how these people hear from you”, "
             + "or tick Email, Text or Call beside each name.";
    }

    private static string? TooManyForTheMac(int texts, SendConditions c) =>
        c.TextsLeftToday is int left && texts > left
            ? $"Your Mac will only send {left} more {(left == 1 ? "text" : "texts")} today, and this send has {texts}. "
              + "The rest will be marked not sent — finish them tomorrow with “Send to the rest” on Sent messages."
            : null;

    private static (string Total, string Line) Cost(int texts, int calls, SendConditions c)
    {
        var parts = Math.Max(1, c.TextParts);
        var cost = (c.TextsCharged ? texts * parts * Prices.TextPart : 0m) + calls * Prices.Call;
        var total = cost.ToString("C2", System.Globalization.CultureInfo.GetCultureInfo("en-US"));

        var lines = new List<string>();
        if (texts > 0)
            lines.Add(!c.TextsCharged
                ? "Texts go from your own phone — Yours Truly adds no charge."
                : parts > 1
                    ? $"{Count(texts, "text")}, each billed as {parts} parts at {Dollars(Prices.TextPart)} a part."
                    : $"{Count(texts, "text")} at {Dollars(Prices.TextPart)} each.");
        if (calls > 0) lines.Add($"{Count(calls, "call")} at about {Dollars(Prices.Call)} each.");
        lines.Add("Email is free.");
        return (total, string.Join(" ", lines));
    }

    private static string Pace(int texts, SendConditions c)
    {
        var line = texts > 1 && c.TextsPaced
            ? $"Texts go out 2 to 11 seconds apart, so {texts} of them take {TextPacing.Describe(TextPacing.Estimate(texts))}. "
              + "Leave Yours Truly open until it says it has finished."
            : "";
        if (c.TextsLeftToday is int left && texts <= left && texts > 0)
            line = (line + $" Your Mac will send {left} more today.").Trim();
        return line;
    }

    /// <summary>Who will be left out, by the name people use rather than the surname
    /// the list is sorted by — "Smith, Smith, Jones" names nobody.</summary>
    public static string DescribeUnreachable(AudienceSummary audience)
    {
        var missing = audience.Unreachable;
        if (missing.Count == 0) return "";

        var names = missing.Take(3).Select(u => u.Person.FullName);
        var more = missing.Count > 3 ? $" and {missing.Count - 3} more" : "";
        return $"{missing.Count} selected {(missing.Count == 1 ? "person has" : "people have")} no way to receive this "
             + $"— {string.Join(", ", names)}{more}. They will be left out and listed afterwards.";
    }

    private static string Confirmation(AudienceSummary audience, int texts, SendConditions c)
    {
        var how = Channels.Deliverable
            .Where(ch => audience.Count(ch) > 0)
            .Select(ch => Count(audience.Count(ch), ch switch
            {
                Channel.Email => "email",
                Channel.Text => "text",
                _ => "phone call",
            }))
            .ToList();

        var said = how.Count switch
        {
            0 => "Nothing",
            1 => how[0],
            _ => $"{string.Join(", ", how.Take(how.Count - 1))} and {how[^1]}",
        };

        var sentences = new List<string>
        {
            texts > 1 && c.TextsPaced
                ? $"{said} — {TextPacing.Describe(TextPacing.Estimate(texts))}; keep Yours Truly open until it finishes."
                : $"{said}. Keep Yours Truly open until it finishes.",
        };

        if (audience.Unreachable.Count > 0)
            sentences.Add(audience.Unreachable.Count == 1
                ? "1 person can’t be reached and will be left out."
                : $"{audience.Unreachable.Count} people can’t be reached and will be left out.");

        if (c.Quota is { Pressure: QuotaPressure.Over } quota)
            sentences.Add($"This is more email than Gmail allows in a day — it has room for {quota.Remaining} more, "
                          + "so the rest won’t go.");

        if (TooManyForTheMac(texts, c) is not null && c.TextsLeftToday is int left)
            sentences.Add($"Your Mac will only send {left} of the texts today.");

        return string.Join(" ", sentences);
    }

    private static string Dollars(decimal amount) =>
        "$" + amount.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Count(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";
}
