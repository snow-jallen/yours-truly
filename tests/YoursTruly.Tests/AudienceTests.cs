using YoursTruly.Core.Domain;

namespace YoursTruly.Tests;

public sealed class AudienceTests
{
    private static Recipient Person(
        string last, string first, int? age = 40,
        Channel channel = Channel.Email, string? email = "someone@example.com",
        string? phone = "+14355550100", int? month = 3, int? day = 4, bool active = true,
        string? notes = null) =>
        Person(last, first, ChannelSet.Of(channel), age, email, phone, month, day, active, notes);

    private static Recipient Person(
        string last, string first, ChannelSet channels, int? age = 40,
        string? email = "someone@example.com", string? phone = "+14355550100",
        int? month = 3, int? day = 4, bool active = true, string? notes = null) =>
        new(Guid.NewGuid(), last, first, $"{last}, {first}", age, month, day,
            channels, email, phone, active) { Notes = notes };

    private static IReadOnlyList<string> Names(IEnumerable<Recipient> people) =>
        people.Select(p => p.LastName).ToList();

    // ---- filtering ------------------------------------------------------------

    [Fact]
    public void Everyone_keeps_everyone_who_is_still_in_the_directory()
    {
        var people = new[] { Person("Ashby", "Miriam"), Person("Gone", "Alvin", active: false) };
        Assert.Equal(["Ashby"], Names(Audience.Select(people)));
    }

    [Fact]
    public void Search_ignores_accents_and_which_apostrophe_was_typed()
    {
        var people = new[] { Person("Ashby", "Zoë"), Person("O’Brien", "Niamh"), Person("Quilley", "Barnaby") };

        Assert.Equal(["Ashby"], Names(Audience.Select(people, new AudienceFilter { Search = "zoe" })));
        Assert.Equal(["O’Brien"], Names(Audience.Select(people, new AudienceFilter { Search = "o'brien" })));
    }

    [Fact]
    public void Accented_names_sort_among_the_plain_ones()
    {
        var people = new[] { Person("Zimmer", "Ann"), Person("Émond", "Luc"), Person("Ford", "Ed") };
        Assert.Equal(["Émond", "Ford", "Zimmer"], Names(Audience.Select(people)));
    }

    /// <summary>Pressing NAME a second time turns the list round. It did not: every name
    /// had the same sort key, so reversing them changed nothing while the heading's
    /// arrow said it had.</summary>
    [Fact]
    public void Sorting_by_name_twice_turns_the_list_round()
    {
        var people = new[] { Person("Zimmer", "Ann"), Person("Émond", "Luc"), Person("Ford", "Ed") };
        Assert.Equal(["Zimmer", "Ford", "Émond"],
            Names(Audience.Select(people, sort: AudienceSort.ByName.Reversed())));
    }

    [Theory]
    [InlineData("O'Brien", "O’Brien")]
    [InlineData("Zoë", "Zoe")]
    [InlineData("Mary  Ann", "mary ann")]
    [InlineData("Smith-Jones", "Smith–Jones")]
    [InlineData(" Ångström ", "angstrom")]
    public void A_name_typed_two_ways_folds_to_one(string one, string other)
    {
        Assert.Equal(TextFold.Fold(one), TextFold.Fold(other));
    }

    [Fact]
    public void Search_looks_at_the_name_the_email_and_the_phone()
    {
        var people = new[]
        {
            Person("Ashby", "Miriam", email: "m.ashby@example.com"),
            Person("Quilley", "Barnaby", email: "barnaby@elsewhere.example"),
        };
        Assert.Equal(["Ashby"], Names(Audience.Select(people, new AudienceFilter { Search = "miriam" })));
        Assert.Equal(["Quilley"], Names(Audience.Select(people, new AudienceFilter { Search = "elsewhere" })));
    }

    [Fact]
    public void A_group_keeps_only_its_members_and_combines_with_the_other_filters()
    {
        var choir = Guid.NewGuid();
        var people = new[]
        {
            Person("Ashby", "Miriam", age: 30) with { Groups = new HashSet<Guid> { choir } },
            Person("Quilley", "Barnaby", age: 70) with { Groups = new HashSet<Guid> { choir } },
            Person("Munk", "Delbert", age: 30),
        };

        Assert.Equal(["Ashby", "Quilley"], Names(Audience.Select(people, new AudienceFilter { Groups = new HashSet<Guid> { choir } })));
        Assert.Equal(["Ashby"], Names(Audience.Select(people,
            new AudienceFilter { Groups = new HashSet<Guid> { choir }, MaxAge = 50 })));
    }

    [Fact]
    public void Ticking_several_groups_keeps_anyone_in_any_of_them()
    {
        Guid choir = Guid.NewGuid(), youth = Guid.NewGuid(), band = Guid.NewGuid();
        var people = new[]
        {
            Person("Ashby", "Miriam") with { Groups = new HashSet<Guid> { choir } },
            Person("Quilley", "Barnaby") with { Groups = new HashSet<Guid> { youth } },
            Person("Munk", "Delbert") with { Groups = new HashSet<Guid> { band } },
            Person("Nobody", "Ida"),
        };

        Assert.Equal(["Ashby", "Quilley"], Names(Audience.Select(people,
            new AudienceFilter { Groups = new HashSet<Guid> { choir, youth } })));
    }

    [Fact]
    public void Somebody_in_two_ticked_groups_is_one_person_and_gets_it_once()
    {
        Guid choir = Guid.NewGuid(), youth = Guid.NewGuid();
        var both = Person("Ashby", "Miriam") with { Groups = new HashSet<Guid> { choir, youth } };
        var people = new[] { both, Person("Quilley", "Barnaby") with { Groups = new HashSet<Guid> { youth } } };

        var chosen = Audience.Select(people, new AudienceFilter { Groups = new HashSet<Guid> { choir, youth } });

        Assert.Equal(["Ashby", "Quilley"], Names(chosen));
        Assert.Equal(2, Audience.Summarise(chosen).Messages);
    }

    [Fact]
    public void No_group_ticked_means_no_group_filter_at_all()
    {
        var people = new[]
        {
            Person("Ashby", "Miriam") with { Groups = new HashSet<Guid> { Guid.NewGuid() } },
            Person("Nobody", "Ida"),
        };

        Assert.Equal(2, Audience.Select(people, new AudienceFilter { Groups = new HashSet<Guid>() }).Count);
        Assert.Equal(2, Audience.Select(people, new AudienceFilter { Groups = null }).Count);
    }

    [Fact]
    public void A_group_picker_says_what_is_ticked_in_as_few_words_as_will_do()
    {
        Assert.Equal("Any group", GroupName.Summary([]));
        Assert.Equal("Choir", GroupName.Summary(["Choir"]));
        Assert.Equal("Choir, Youth", GroupName.Summary(["Choir", "Youth"]));
        Assert.Equal("2 groups", GroupName.Summary(["Activities committee", "Youth leaders"]));
        Assert.Equal("3 groups", GroupName.Summary(["A", "B", "C"]));
    }

    [Fact]
    public void The_record_of_a_send_names_every_group_it_went_to()
    {
        Assert.Equal("", GroupName.Describe([]));
        Assert.Equal("Choir", GroupName.Describe(["Choir"]));
        Assert.Equal("Choir or Youth leaders", GroupName.Describe(["Choir", "Youth leaders"]));
        Assert.Equal("Band, Choir or Youth leaders", GroupName.Describe(["Band", "Choir", "Youth leaders"]));
    }

    [Fact]
    public void A_group_does_not_bring_back_someone_who_has_left_the_directory()
    {
        var choir = Guid.NewGuid();
        var people = new[] { Person("Gone", "Alvin", active: false) with { Groups = new HashSet<Guid> { choir } } };
        Assert.Empty(Audience.Select(people, new AudienceFilter { Groups = new HashSet<Guid> { choir } }));
    }

    [Theory]
    [InlineData("  Activities   committee ", "Activities committee")]
    [InlineData("\tChoir\n", "Choir")]
    [InlineData("   ", null)]
    [InlineData(null, null)]
    public void A_group_name_is_tidied_before_it_is_kept(string? typed, string? kept) =>
        Assert.Equal(kept, GroupName.Clean(typed));

    [Fact]
    public void Group_names_that_differ_only_in_case_or_spacing_are_the_same_name() =>
        Assert.True(GroupName.Same("ward reps", "  Ward  Reps"));

    [Fact]
    public void A_persons_groups_read_as_one_line_in_alphabetical_order()
    {
        Guid choir = Guid.NewGuid(), youth = Guid.NewGuid(), gone = Guid.NewGuid();
        var names = new Dictionary<Guid, string> { [youth] = "Youth leaders", [choir] = "choir" };

        Assert.Equal("choir · Youth leaders", GroupName.Line([youth, choir, gone], names));
        Assert.Equal("", GroupName.Line([], names));
        Assert.Equal("", GroupName.Line([gone], names));
    }

    [Fact]
    public void Searching_finds_a_tag_written_in_somebody_s_note()
    {
        var people = new[]
        {
            Person("Ashgrove", "Adelaide", notes: "#choir, brings the keyboard"),
            Person("Quilley", "Barnaby", notes: "needs a ride"),
            Person("Winslade", "Verity"),
        };

        Assert.Equal(["Ashgrove"], Names(Audience.Select(people, new AudienceFilter { Search = "#choir" })));
        Assert.Equal(["Quilley"], Names(Audience.Select(people, new AudienceFilter { Search = "ride" })));
    }

    [Fact]
    public void A_note_search_is_case_insensitive_like_the_rest()
    {
        var people = new[] { Person("Ashgrove", "Adelaide", notes: "Choir") };
        Assert.Single(Audience.Select(people, new AudienceFilter { Search = "CHOIR" }));
    }

    [Fact]
    public void A_tag_search_combines_with_the_other_filters()
    {
        var people = new[]
        {
            Person("Ashgrove", "Adelaide", age: 30, notes: "#choir"),
            Person("Quilley", "Barnaby", age: 70, notes: "#choir"),
        };

        var kept = Audience.Select(people, new AudienceFilter { Search = "#choir", MaxAge = 50 });

        Assert.Equal(["Ashgrove"], Names(kept));
    }

    [Fact]
    public void Search_finds_a_number_typed_the_way_the_report_prints_it()
    {
        var people = new[] { Person("Winslade", "Verity", phone: "+14355550199") };
        Assert.Single(Audience.Select(people, new AudienceFilter { Search = "555-0199" }));
        Assert.Single(Audience.Select(people, new AudienceFilter { Search = "(435) 555 0199" }));
    }

    [Fact]
    public void An_age_range_leaves_out_anyone_whose_age_was_never_printed()
    {
        var people = new[]
        {
            Person("Lathrop", "A", age: 30), Person("Old", "B", age: 70), Person("Unknown", "C", age: null),
        };
        var kept = Audience.Select(people, new AudienceFilter { MinAge = 25, MaxAge = 50 });
        Assert.Equal(["Lathrop"], Names(kept));
    }

    [Fact]
    public void An_age_bound_is_inclusive()
    {
        var people = new[] { Person("Edge", "A", age: 50) };
        Assert.Single(Audience.Select(people, new AudienceFilter { MaxAge = 50 }));
        Assert.Single(Audience.Select(people, new AudienceFilter { MinAge = 50 }));
    }

    [Fact]
    public void Any_channel_and_no_channel_chosen_are_different_questions()
    {
        var people = new[]
        {
            Person("Chose", "A", channel: Channel.Text),
            Person("Never", "B", channel: Channel.None),
        };

        Assert.Equal(2, Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.Any }).Count);
        Assert.Equal(["Never"], Names(Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.NoneChosen })));
        Assert.Equal(["Chose"], Names(Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.Is(Channel.Text) })));
    }

    [Fact]
    public void A_default_filter_does_not_constrain_the_channel()
    {
        var people = new[] { Person("Never", "B", channel: Channel.None) };
        Assert.Single(Audience.Select(people, new AudienceFilter()));
    }

    [Fact]
    public void Criteria_combine_with_and()
    {
        var team = Guid.NewGuid();
        var people = new[]
        {
            Person("Both", "A", age: 40) with { Groups = new HashSet<Guid> { team } },
            Person("GroupOnly", "B", age: 80) with { Groups = new HashSet<Guid> { team } },
            Person("AgeOnly", "C", age: 40),
        };
        var kept = Audience.Select(people, new AudienceFilter { Groups = new HashSet<Guid> { team }, MaxAge = 50 });
        Assert.Equal(["Both"], Names(kept));
    }

    [Fact]
    public void Birthday_filtering_is_by_month_because_no_year_is_printed()
    {
        var people = new[] { Person("Sep", "A", month: 9, day: 4), Person("Mar", "B", month: 3, day: 4) };
        Assert.Equal(["Sep"], Names(Audience.Select(people, new AudienceFilter { BirthdayMonth = 9 })));
    }

    [Fact]
    public void Inactive_people_can_be_asked_for_deliberately()
    {
        var people = new[] { Person("Here", "A"), Person("Gone", "B", active: false) };
        Assert.Equal(2, Audience.Select(people, new AudienceFilter { ActiveOnly = false }).Count);
    }

    // ---- sorting --------------------------------------------------------------

    [Fact]
    public void Channels_sort_in_the_order_the_chips_are_shown_in()
    {
        var people = new[]
        {
            Person("Calls", "A", channel: Channel.Voice),
            Person("Texts", "B", channel: Channel.Text),
            Person("Undecided", "C", ChannelSet.None),
            Person("Mails", "D", channel: Channel.Email),
        };

        // Somebody who chose several sorts by the first of them, and somebody who chose
        // nothing goes to the bottom rather than to either end.
        Assert.Equal(["Mails", "Texts", "Calls", "Undecided"],
            Names(Audience.Sort(people, AudienceSort.ByChannel)));
    }

    [Fact]
    public void Birthdays_sort_by_month_then_day()
    {
        var people = new[]
        {
            Person("Late", "A", month: 12, day: 1),
            Person("Early", "B", month: 1, day: 30),
            Person("Middle", "C", month: 1, day: 31),
        };
        Assert.Equal(["Early", "Middle", "Late"], Names(Audience.Sort(people, AudienceSort.ByBirthday)));
    }

    [Fact]
    public void Unknown_values_stay_at_the_bottom_whichever_way_the_sort_runs()
    {
        var people = new[]
        {
            Person("Unknown", "A", age: null),
            Person("Lathrop", "B", age: 30),
            Person("Old", "C", age: 80),
        };
        Assert.Equal(["Lathrop", "Old", "Unknown"], Names(Audience.Sort(people, AudienceSort.ByAge)));
        Assert.Equal(["Old", "Lathrop", "Unknown"], Names(Audience.Sort(people, AudienceSort.ByAge.Reversed())));
    }

    [Fact]
    public void People_with_the_same_sort_value_stay_in_name_order()
    {
        var people = new[]
        {
            Person("Wilson", "A", age: 40), Person("Ashgrove", "B", age: 40), Person("Møller", "C", age: 40),
        };
        Assert.Equal(["Ashgrove", "Møller", "Wilson"], Names(Audience.Sort(people, AudienceSort.ByAge)));
    }

    // ---- reachability ---------------------------------------------------------

    [Fact]
    public void Someone_who_prefers_email_without_an_email_cannot_be_reached()
    {
        var person = Person("Ashby", "Miriam", channel: Channel.Email, email: null);
        Assert.False(person.CanReceive);
        Assert.Equal(UnreachableReason.MissingAddress, person.Reachability.Reason);
    }

    [Fact]
    public void Someone_with_no_channel_chosen_says_so_rather_than_guessing_one()
    {
        var person = Person("Yardley", "Carma", channel: Channel.None);
        Assert.Equal(UnreachableReason.NoChannelChosen, person.Reachability.Reason);
        Assert.Null(person.Reachability.Address);
    }

    [Fact]
    public void A_channel_the_app_cannot_send_on_yet_is_called_out()
    {
        var person = Person("Future", "A", channel: Channel.WhatsApp);
        Assert.Equal(UnreachableReason.ChannelNotSupported, person.Reachability.Reason);
    }

    [Fact]
    public void Text_and_voice_both_reach_a_person_at_their_phone()
    {
        Assert.Equal("+14355550100", Person("A", "B", channel: Channel.Text).Reachability.Address);
        Assert.Equal("+14355550100", Person("A", "B", channel: Channel.Voice).Reachability.Address);
    }

    // ---- several channels at once ---------------------------------------------

    [Fact]
    public void Somebody_who_ticked_two_channels_is_two_deliveries()
    {
        var person = Person("Ashgrove", "Adelaide", ChannelSet.Of(Channel.Email, Channel.Text));

        Assert.Equal(2, person.Deliveries.Count);
        Assert.Equal([Channel.Email, Channel.Text], person.Deliveries.Select(d => d.Channel));
        Assert.Equal("someone@example.com", person.Deliveries[0].Address);
        Assert.Equal("+14355550100", person.Deliveries[1].Address);
    }

    [Fact]
    public void One_channel_working_is_enough_to_reach_somebody()
    {
        // Ticked both, but there is no e-mail address on file. The text still goes.
        var person = Person("Ashgrove", "Adelaide", ChannelSet.Of(Channel.Email, Channel.Text), email: null);

        Assert.True(person.CanReceive);
        Assert.Equal([Channel.Text], person.Deliveries.Select(d => d.Channel));
    }

    [Fact]
    public void The_summary_counts_messages_as_well_as_people()
    {
        var people = new[]
        {
            Person("Both", "A", ChannelSet.Of(Channel.Email, Channel.Text)),
            Person("Mail", "B", ChannelSet.Of(Channel.Email)),
        };

        var summary = Audience.Summarise(people);

        // Two people, three messages. Both numbers matter: one is who hears from you,
        // the other is what it costs.
        Assert.Equal(2, summary.WillReceive);
        Assert.Equal(3, summary.Messages);
        Assert.Equal(2, summary.Count(Channel.Email));
        Assert.Equal(1, summary.Count(Channel.Text));
    }

    [Fact]
    public void An_override_is_one_message_each_however_many_channels_were_ticked()
    {
        var people = new[] { Person("Both", "A", ChannelSet.Of(Channel.Email, Channel.Text)) };

        var summary = Audience.Summarise(people, Channel.Text);
        Assert.Equal(1, summary.Messages);
        Assert.Equal(1, summary.Count(Channel.Text));
        Assert.Equal(0, summary.Count(Channel.Email));
    }

    [Fact]
    public void Filtering_by_channel_keeps_anyone_who_ticked_it_whatever_else_they_ticked()
    {
        var people = new[]
        {
            Person("Both", "A", ChannelSet.Of(Channel.Email, Channel.Text)),
            Person("Mail", "B", ChannelSet.Of(Channel.Email)),
            Person("None", "C", ChannelSet.None),
        };

        Assert.Equal(["Both"],
            Names(Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.Is(Channel.Text) })));
        Assert.Equal(["Both", "Mail"],
            Names(Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.Is(Channel.Email) })));
        Assert.Equal(["None"],
            Names(Audience.Select(people, new AudienceFilter { Channel = ChannelFilter.NoneChosen })));
    }

    // ---- the summary above the Send button -------------------------------------

    [Fact]
    public void Overriding_the_channel_reaches_people_who_never_chose_one()
    {
        var people = new[]
        {
            Person("Never", "A", channel: Channel.None),
            Person("Mail", "B", channel: Channel.Email),
        };

        // Nobody is reachable on their own preference; both are by text.
        Assert.Equal(1, Audience.Summarise(people).WillReceive);
        Assert.Equal(2, Audience.Summarise(people, Channel.Text).WillReceive);
        Assert.Equal(2, Audience.Summarise(people, Channel.Text).Count(Channel.Text));
    }

    [Fact]
    public void Overriding_to_a_channel_someone_has_no_address_for_still_says_so()
    {
        var people = new[] { Person("NoEmail", "A", channel: Channel.Text, email: null) };

        Assert.Equal(1, Audience.Summarise(people).WillReceive);

        var forced = Audience.Summarise(people, Channel.Email);
        Assert.Equal(0, forced.WillReceive);
        Assert.Equal(UnreachableReason.MissingAddress, Assert.Single(forced.Unreachable).Why.Reason);
    }

    [Fact]
    public void An_override_still_cannot_reach_somebody_who_has_left_the_directory()
    {
        var gone = Person("Gone", "A", channel: Channel.Email, active: false);
        Assert.Equal(UnreachableReason.NotInDirectory, gone.ReachabilityVia(Channel.Text).Reason);
    }

    [Fact]
    public void The_summary_counts_each_channel_and_names_who_gets_nothing()
    {
        var people = new[]
        {
            Person("Mail1", "A", channel: Channel.Email),
            Person("Mail2", "B", channel: Channel.Email),
            Person("Text1", "C", channel: Channel.Text),
            Person("NoEmail", "D", channel: Channel.Email, email: null),
            Person("NoChannel", "E", channel: Channel.None),
        };

        var summary = Audience.Summarise(people);

        Assert.Equal(5, summary.Chosen);
        Assert.Equal(3, summary.WillReceive);
        Assert.Equal(2, summary.Count(Channel.Email));
        Assert.Equal(1, summary.Count(Channel.Text));
        Assert.Equal(0, summary.Count(Channel.Voice));
        Assert.Equal(["NoEmail", "NoChannel"], summary.Unreachable.Select(u => u.Person.LastName));
    }
}
