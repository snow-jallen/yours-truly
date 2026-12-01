using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Messaging;
using YoursTruly.App.Sending;
using YoursTruly.Messaging.Relay;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App.ViewModels;

public sealed partial class SendRow : ObservableObject
{
    private readonly Action<Guid, bool> _pick;
    private readonly Func<Guid, ChannelSet, Task> _choose;

    public SendRow(Recipient person, Action<Guid, bool> pick, Func<Guid, ChannelSet, Task> choose)
    {
        Person = person;
        _pick = pick;
        _choose = choose;
        _channels = person.PreferredChannels;
    }

    public Recipient Person { get; }
    public Guid Id => Person.Id;
    public string Name => Person.SortName;
    public string Age => Person.Age?.ToString() ?? "—";
    public string Birthday => Core.Domain.Birthday.Short(Person.BirthMonth, Person.BirthDay);

    /// <summary>Editable here as well as on the People screen: deciding how to reach
    /// somebody usually occurs to you while looking at who is about to be sent to.</summary>
    [ObservableProperty] private ChannelSet _channels;

    public bool IsEmail => Channels.Has(Channel.Email);
    public bool IsText => Channels.Has(Channel.Text);
    public bool IsVoice => Channels.Has(Channel.Voice);
    public bool NoChannel => Channels.IsEmpty;

    [RelayCommand] private Task ChooseEmail() => Toggle(Channel.Email);
    [RelayCommand] private Task ChooseText() => Toggle(Channel.Text);
    [RelayCommand] private Task ChooseVoice() => Toggle(Channel.Voice);

    private async Task Toggle(Channel channel)
    {
        Channels = Channels.Toggle(channel);
        await _choose(Person.Id, Channels);
    }

    partial void OnChannelsChanged(ChannelSet value)
    {
        foreach (var name in (string[])["IsEmail", "IsText", "IsVoice", "NoChannel", "CanReceive", "GoesTo"])
            OnPropertyChanged(name);
    }

    private Recipient AsChosen => Person with { PreferredChannels = Channels };

    public bool CanReceive => AsChosen.CanReceive;

    /// <summary>Where this message would actually land, in the form people read rather
    /// than the form a service dials — every address, because somebody who ticked two
    /// channels gets two messages and both are worth seeing before pressing Send.</summary>
    public string GoesTo
    {
        get
        {
            var going = AsChosen.Deliveries;
            return going.Count == 0
                ? Problem
                : string.Join(", ", going
                    .Select(r => r.Channel is Channel.Email ? r.Address! : PhoneFormat.ForDisplay(r.Address))
                    .Distinct());
        }
    }

    public string Note => Person.Notes ?? "";
    public bool HasNote => Person.HasNote;

    // What a screen reader says for each chip: which channel, for whom.
    public string EmailLabel => $"Email {Person.FullName}";
    public string TextLabel => $"Text {Person.FullName}";
    public string CallLabel => $"Phone call {Person.FullName}";

    private string Problem => Unreachable.Short(AsChosen);

    [ObservableProperty] private bool _isSelected = true;

    partial void OnIsSelectedChanged(bool value) => _pick(Id, value);
}

/// <summary>The Send screen. Who it goes to is chosen on the left; what to say, what
/// pressing Send would do, and the button itself are on the right.
///
/// The send itself is not kept here. It belongs to <see cref="SendSession"/>, which
/// lives as long as the window: this screen is rebuilt whenever another list is opened,
/// and a send that belonged to it would be orphaned with nothing to stop a second one.</summary>
public sealed partial class SendViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly ISettingsStore store;
    private readonly bool _isMac;
    private readonly DraftStore _drafts;
    private readonly Func<Task>? _showSent;

    public SendViewModel(
        AppServices services, ISettingsStore store, bool? isMac = null,
        SendSession? session = null, DraftStore? drafts = null, Func<Task>? showSent = null)
    {
        this.services = services;
        this.store = store;
        _isMac = isMac ?? OperatingSystem.IsMacOS();
        Session = session ?? new SendSession(services, store);
        _drafts = drafts ?? DraftStore.Beside(services.SettingsPath);
        _showSent = showSent;
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SendSession.IsSending)) OnSessionChanged();
        };
    }

    /// <summary>The send that is running or last ran, whichever screen started it.</summary>
    public SendSession Session { get; }

    /// <summary>True while a send is running — this screen's or one started before it
    /// was rebuilt.</summary>
    public bool Sending => Session.IsSending;

    private void OnSessionChanged()
    {
        OnPropertyChanged(nameof(Sending));
        if (!Session.IsSending) Confirming = false;
        RefreshCanSend();
    }

    private IReadOnlyList<Recipient> _all = [];
    private readonly HashSet<Guid> _deselected = [];
    private AudienceSort _sort = AudienceSort.ByName;

    public const string AnyChannel = "Any channel";
    public const string NoChannelChosen = "No channel chosen";
    public const string AnyMonth = "Any birthday";

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _channel = AnyChannel;
    [ObservableProperty] private string _birthdayMonth = AnyMonth;
    [ObservableProperty] private string _minAge = "";
    [ObservableProperty] private string _maxAge = "";
    /// <summary>Every group, each tickable. Several may be ticked, and then the list
    /// is everyone in any of them.</summary>
    [ObservableProperty] private IReadOnlyList<GroupPick> _groupPicks = [];

    /// <summary>What the group picker says while closed: "Any group", a name, or how many.</summary>
    [ObservableProperty] private string _groupLabel = GroupName.AnyGroup;

    public bool HasGroupPicks => GroupPicks.Count > 0;

    partial void OnGroupPicksChanged(IReadOnlyList<GroupPick> value) => OnPropertyChanged(nameof(HasGroupPicks));

    /// <summary>Set while several ticks change at once, so the list is rebuilt once
    /// rather than once per group.</summary>
    private bool _pickingGroups;

    private IReadOnlyList<GroupPick> TickedGroups => [.. GroupPicks.Where(g => g.IsTicked)];

    // --- sending an earlier message again -----------------------------------------

    /// <summary>Why some people are unticked, when this screen was opened from Sent
    /// messages. They are unticked, not hidden, and this line says why.</summary>
    [ObservableProperty] private string _followUpLine = "";

    /// <summary>The line under it: what to do if the ticks are not what was wanted.</summary>
    [ObservableProperty] private string _followUpDetail = "";

    /// <summary>People whose copy was with the provider when an earlier send stopped.
    /// Never ticked again by default — and said, so nobody is left out silently.</summary>
    [ObservableProperty] private string _followUpMaybe = "";

    public bool HasFollowUpMaybe => FollowUpMaybe.Length > 0;

    partial void OnFollowUpMaybeChanged(string value) => OnPropertyChanged(nameof(HasFollowUpMaybe));

    private IReadOnlySet<Guid> _leftOut = new HashSet<Guid>();
    private int _leftOutShown;

    /// <summary>The earlier send this screen was opened from, and the message it sent.
    /// A send of that same message is recorded as following it, so who has it is
    /// counted across both — otherwise the earlier one goes on offering "Send to the
    /// rest" after the rest have it. A changed message is a new one, and follows nothing.</summary>
    private EarlierSend? _follows;

    public bool IsFollowUp => FollowUpLine.Length > 0;
    public bool CanTickLeftOut => _leftOutShown > 0;

    partial void OnFollowUpLineChanged(string value)
    {
        OnPropertyChanged(nameof(IsFollowUp));
        OnPropertyChanged(nameof(CanTickLeftOut));
    }

    // --- saving the ticked people as a group ---------------------------------------
    [ObservableProperty] private bool _savingGroup;
    [ObservableProperty] private string _newGroupName = "";
    [ObservableProperty] private string _groupStatus = "";

    /// <summary>Overrides everyone's preference for this one send — for something
    /// urgent enough to text the people who would normally be e-mailed.</summary>
    [ObservableProperty] private SendVia _sendVia = SendVia.EachPersonsChoice;

    [ObservableProperty] private string _subject = "";
    [ObservableProperty] private string _body = "";
    [ObservableProperty] private string _messagePreview = "";
    [ObservableProperty] private string _lengthLine = "";
    [ObservableProperty] private string _senderLine = "";

    // --- how the people who prefer a call will hear this -------------------------
    [ObservableProperty] private bool _speakAloud = true;
    [ObservableProperty] private string _recordingUrl = "";
    [ObservableProperty] private string _voiceStatus = "";
    [ObservableProperty] private bool _voiceBusy;

    public bool UseMyVoice
    {
        get => !SpeakAloud;
        set => SpeakAloud = !value;
    }

    public bool HasRecording => RecordingUrl.Length > 0;

    partial void OnSpeakAloudChanged(bool value)
    {
        OnPropertyChanged(nameof(UseMyVoice));
        VoiceStatus = value
            ? "Twilio will read the message out."
            : HasRecording ? "Your recording will play." : "Record yourself reading it, then it will play.";
    }

    partial void OnRecordingUrlChanged(string value) => OnPropertyChanged(nameof(HasRecording));

    [ObservableProperty] private string _matchLine = "";
    [ObservableProperty] private string _selectedLine = "";
    [ObservableProperty] private int _emailCount;
    [ObservableProperty] private int _textCount;
    [ObservableProperty] private int _voiceCount;
    [ObservableProperty] private string _costLine = "";
    [ObservableProperty] private string _costTotal = "$0.00";
    [ObservableProperty] private string _paceLine = "";

    /// <summary>Gmail's daily limit, and how near this list is to it. Hidden entirely
    /// when the account is not Gmail, because then Yours Truly has no idea what the
    /// limit is and a made-up bar is worse than none.</summary>
    [ObservableProperty] private bool _quotaShown;

    [ObservableProperty] private string _quotaCount = "";
    [ObservableProperty] private string _quotaDetail = "";
    [ObservableProperty] private double _quotaFill;
    [ObservableProperty] private string _quotaAdvice = "";
    [ObservableProperty] private bool _quotaLoud;

    /// <summary>E-mails this list has sent in the last 24 hours, re-counted on load and
    /// after every send.</summary>
    private int _emailsSentRecently;

    private GmailQuota? _quota;
    [ObservableProperty] private string _unreachableLine = "";
    [ObservableProperty] private bool _anyUnreachable;
    [ObservableProperty] private string _sendLabel = "Send";

    /// <summary>How many of the ticked people a message would actually reach.</summary>
    [ObservableProperty] private int _willReceive;

    /// <summary>What pressing Send would do, worked out in Core. Replaced on every change
    /// of who is ticked, how it goes or what it says.</summary>
    private SendPlan? _plan;

    /// <summary>Everything that stops the send, each on its own line, beside the
    /// button. Empty when it can go.</summary>
    [ObservableProperty] private string _whyNotSending = "";

    /// <summary>What does not stop the send but should be read first: no subject on
    /// the e-mails, more texts than the Mac will send today.</summary>
    [ObservableProperty] private string _warningLine = "";

    public bool HasWhyNot => WhyNotSending.Length > 0;
    public bool HasWarning => WarningLine.Length > 0;

    partial void OnWhyNotSendingChanged(string value) => OnPropertyChanged(nameof(HasWhyNot));
    partial void OnWarningLineChanged(string value) => OnPropertyChanged(nameof(HasWarning));

    /// <summary>Pressing Send with nothing to send used to do nothing at all. It is
    /// disabled now, and <see cref="WhyNotSending"/> says what is missing.</summary>
    public bool CanSend => !Sending && !Confirming && (_plan?.CanSend ?? false);

    partial void OnWillReceiveChanged(int value) => RefreshCanSend();

    private void RefreshCanSend()
    {
        WhyNotSending = Sending || _plan is null ? "" : string.Join("\n", _plan.Problems);
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(CanCopy));
        SendCommand.NotifyCanExecuteChanged();
    }

    /// <summary>A line of this screen's own — the refusal when the route cannot work
    /// here. How a send went is <see cref="SendSession.ResultLine"/>, which outlives
    /// this screen.</summary>
    [ObservableProperty] private string _status = "";

    public bool HasStatus => Status.Length > 0;
    partial void OnStatusChanged(string value) => OnPropertyChanged(nameof(HasStatus));

    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private string _blockedReason = "";

    public bool IsBlocked => BlockedReason.Length > 0;

    partial void OnBlockedReasonChanged(string value) => OnPropertyChanged(nameof(IsBlocked));

    // --- asking before a big send ---------------------------------------------------

    /// <summary>Showing "Send this to 427 people?" in place of the button.</summary>
    [ObservableProperty] private bool _confirming;
    [ObservableProperty] private string _confirmTitle = "";
    [ObservableProperty] private string _confirmDetail = "";

    partial void OnConfirmingChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowSendButton));
        RefreshCanSend();
    }

    public bool ShowSendButton => !Confirming && !IsBlocked;

    // --- the settings this screen reads, read once per visit -------------------------

    /// <summary>True when texts on the chosen route have to be spaced out. Read once
    /// per visit rather than in Summarise, which runs on every tick of the filters.</summary>
    private bool _paced = true;

    private bool _textsCharged;
    private bool _signed;
    private IReadOnlyDictionary<Core.Domain.Channel, IMessageSender> _senders =
        new Dictionary<Core.Domain.Channel, IMessageSender>();

    /// <summary>What the Mac texting for this computer last said it would still send
    /// today, and anything worth saying about it.</summary>
    private int? _textsLeftToday;
    private string _relayWarning = "";
    private DateTimeOffset _relayAsked = DateTimeOffset.MinValue;

    private void CheckRoute()
    {
        var settings = store.Load();
        _paced = settings.TextVia.NeedsPacing();
        _textsCharged = settings.TextVia is TextTransport.Twilio;
        _signed = Signature.Clean(settings.Signature) is not null;
        _quota = GmailQuota.For(settings.EmailAs.Host, settings.EmailAs.Address);
        _senders = Session.SendersFor(settings);
        if (settings.TextVia is not TextTransport.MacRelay) { _textsLeftToday = null; _relayWarning = ""; }

        BlockedReason = settings.TextVia == TextTransport.MacMessages && !_isMac
            ? "Texts cannot go out from this computer: Yours Truly is set to send from your iPhone, which needs to run on a Mac. Open Setup and choose “through Yours Truly on a Mac”, which reaches a Mac over the network, or Twilio, or your Android phone."
            : "";
        OnPropertyChanged(nameof(ShowSendButton));
    }

    /// <summary>Asks the Mac how many more texts it will send today. Once per visit and
    /// at most once a minute, never per keystroke: it is a trip across the network.</summary>
    private async Task AskTheMacAsync()
    {
        if (!_senders.TryGetValue(Core.Domain.Channel.Text, out var text) || text is not RelayTextSender relay
            || !relay.IsConfigured) return;
        if (DateTimeOffset.UtcNow - _relayAsked < TimeSpan.FromMinutes(1)) return;
        _relayAsked = DateTimeOffset.UtcNow;

        try
        {
            var status = await relay.PingAsync();
            _textsLeftToday = status is { Ok: true, Paused: false } ? status.DayLeft : null;
            _relayWarning = status is { Ok: true, Paused: false } ? "" : status.Message;
            Log.Record("send.relay-asked", Log.Details(("ok", status.Ok), ("paused", status.Paused), ("dayLeft", status.DayLeft)));
        }
        catch (Exception e)
        {
            Log.Failure("send.relay-asked", e);
            _textsLeftToday = null;
            _relayWarning = "";
        }
        Summarise();
    }

    public ObservableCollection<SendRow> Rows { get; } = [];
    public IReadOnlyList<string> ChannelOptions { get; } =
        [AnyChannel, "Email", "Text", "Phone call", NoChannelChosen];
    public IReadOnlyList<SendVia> SendViaOptions => SendVia.All;

    public IReadOnlyList<string> MonthOptions { get; } = [AnyMonth, .. Core.Domain.Birthday.MonthNames];

    public IReadOnlyList<ChannelRuleChoice> ChannelRuleOptions => ChannelRuleChoice.All;

    /// <summary>Set while the boxes are being filled from a saved draft or an earlier
    /// send, so filling them does not count as typing.</summary>
    private bool _filling;
    private bool _draftRestored;

    public async Task LoadAsync()
    {
        await using var db = services.Db();
        _all = await new DirectoryService(db).RecipientsAsync();
        await LoadGroupsAsync(db);
        await CountRecentEmailAsync(db);
        Loaded = true;
        OnSpeakAloudChanged(SpeakAloud);
        CheckRoute();
        RestoreDraft();
        Refresh();
        RefreshMessage();
        await AskTheMacAsync();
    }

    // --- the draft --------------------------------------------------------------------

    /// <summary>The message being written comes back when the screen does — after the
    /// window was closed, another list was opened, or an update restarted the app.</summary>
    private void RestoreDraft()
    {
        if (_draftRestored || services.DatabasePath is not { } list) return;
        _draftRestored = true;
        if (Subject.Length > 0 || Body.Length > 0) return;
        if (_drafts.Load(list) is not { } draft) return;

        _filling = true;
        try
        {
            Subject = draft.Subject;
            Body = draft.Body;
            SendVia = SendVia.For(draft.Via);
        }
        finally { _filling = false; }
        Log.Record("draft.restored", Log.Details(("length", draft.Body.Length)));
    }

    private void SaveDraft()
    {
        if (_filling || !Loaded || services.DatabasePath is not { } list) return;
        _drafts.Save(list, new Draft(Subject, Body, SendVia.Channel));
    }

    partial void OnSubjectChanged(string value)
    {
        SaveDraft();
        Summarise();
    }

    partial void OnBodyChanged(string value)
    {
        // The message is the script. Once it changes, a recording of the old wording is
        // worse than none — it would go out sounding confident and be wrong.
        if (HasRecording)
        {
            RecordingUrl = "";
            VoiceStatus = "The message changed, so the recording was cleared. Record it again before sending.";
        }

        SaveDraft();
        RefreshMessage();
    }

    /// <summary>How long Twilio keeps the line open for a recording, and so how long
    /// this waits for one: 60 tries, three seconds apart.</summary>
    private const int RecordingTries = 60;

    /// <summary>Rings the user, reads them the message so they are not improvising, and
    /// records them reading it. Waits for the recording rather than making them press
    /// another button at exactly the right moment — and says up front how long it waits.</summary>
    [RelayCommand]
    private async Task RecordVoiceAsync()
    {
        VoiceBusy = true;
        try
        {
            var settings = store.Load();
            var sender = MessageSenders.Voice(settings);
            var session = await sender.StartRecordingAsync();

            Log.Record("voice.record", Log.Details(("started", session is { CallSid.Length: > 0 })));

            if (session is null || session.CallSid.Length == 0)
            {
                VoiceStatus = session?.Message ?? "Fill in your Twilio details and your own number on the Setup screen first.";
                return;
            }

            VoiceStatus = session.Message
                + " You have 3 minutes to answer, read it after the beep and hang up — Yours Truly picks the recording up once you do.";

            for (var attempt = 0; attempt < RecordingTries; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(3));
                var url = await sender.CollectRecordingAsync(session.CallSid);
                if (url is null) continue;

                RecordingUrl = url;
                SpeakAloud = false;
                VoiceStatus = "Got it. That is what the people who prefer a call will hear.";
                return;
            }

            VoiceStatus = "Three minutes went by without a recording, so Yours Truly stopped waiting. "
                + "Press “Record it now” to try again, and hang up once you have read the message.";
        }
        catch (Exception e)
        {
            Log.Failure("voice.record", e);
            VoiceStatus = "Yours Truly could not record that. Check your Twilio details on the Setup screen, then try again.";
        }
        finally { VoiceBusy = false; }
    }

    /// <summary>Calls the user and plays exactly what everyone else would hear.</summary>
    [RelayCommand]
    private async Task PreviewVoiceAsync()
    {
        VoiceBusy = true;
        try
        {
            var settings = store.Load();
            if (settings.Twilio.TestNumber.Trim().Length == 0)
            {
                VoiceStatus = "Type your own mobile number into ‘Your mobile’ at the top of the Setup screen, so there is somewhere to send it.";
                return;
            }

            var sender = MessageSenders.Voice(settings);
            var outcome = await sender.PreviewAsync(
                settings.Twilio.TestNumber.Trim(),
                new OutgoingMessage(Subject, Signed, HasRecording ? RecordingUrl : null, SpeakAloud));

            Log.Record("voice.preview", Log.Details(
                ("ok", outcome.Status == SendStatus.Sent),
                ("mode", HasRecording ? "recording" : "spoken"),
                ("error", Redact.Failure(outcome.Error))));

            VoiceStatus = outcome.Status == SendStatus.Sent
                ? $"Calling {PhoneFormat.ForDisplay(settings.Twilio.TestNumber)} now — answer it to hear what they will hear."
                : outcome.Error ?? "Yours Truly could not place the call.";
        }
        catch (Exception e)
        {
            Log.Failure("voice.preview", e);
            VoiceStatus = "Yours Truly could not place the call. Check your Twilio details on the Setup screen, then try again.";
        }
        finally { VoiceBusy = false; }
    }

    // --- sending a copy to yourself first ---------------------------------------------

    [ObservableProperty] private string _copyLine = "";
    [ObservableProperty] private bool _copyBusy;

    public bool HasCopyLine => CopyLine.Length > 0;
    partial void OnCopyLineChanged(string value) => OnPropertyChanged(nameof(HasCopyLine));
    partial void OnCopyBusyChanged(bool value) => OnPropertyChanged(nameof(CanCopy));

    public bool CanCopy => !CopyBusy && !Sending && Body.Trim().Length > 0;

    /// <summary>This exact message, signed, to the user's own e-mail address and own
    /// mobile, by each way this send will go — to read it as everybody else will before
    /// four hundred people do. Recorded nowhere: it is not a send to anybody on the list.</summary>
    [RelayCommand]
    private async Task SendMeACopyAsync()
    {
        CopyBusy = true;
        try
        {
            var settings = store.Load();
            var senders = Session.SendersFor(settings);
            var message = new OutgoingMessage(Subject, Signed, HasRecording ? RecordingUrl : null, SpeakAloud);

            var ways = new List<(Core.Domain.Channel Channel, string Address, string Shown)>();
            var missing = new List<string>();
            var noneChosen = EmailCount + TextCount + VoiceCount == 0;

            if (EmailCount > 0 || noneChosen)
            {
                if (settings.Email.Address.Trim() is { Length: > 0 } mine) ways.Add((Core.Domain.Channel.Email, mine, mine));
                else missing.Add("your e-mail address");
            }
            if (TextCount > 0)
            {
                if (settings.Twilio.TestNumber.Trim() is { Length: > 0 } mobile)
                    ways.Add((Core.Domain.Channel.Text, mobile, PhoneFormat.ForDisplay(mobile)));
                else missing.Add("your own mobile number");
            }

            var said = new List<string>();
            foreach (var (channel, address, shown) in ways)
            {
                if (!senders.TryGetValue(channel, out var sender) || !sender.IsConfigured)
                {
                    said.Add($"{(channel is Core.Domain.Channel.Email ? "Email" : "Texting")} isn’t set up yet, so no copy went that way.");
                    continue;
                }

                var outcome = await sender.SendAsync(address, message);
                Log.Record("send.copy", Log.Details(
                    ("channel", channel.ToWire()), ("ok", outcome.Status == SendStatus.Sent),
                    ("address", Redact.Address(address)), ("error", Redact.Failure(outcome.Error))));
                said.Add(outcome.Status == SendStatus.Sent
                    ? $"A copy went to {shown} by {(channel is Core.Domain.Channel.Email ? "email" : "text")}."
                    : $"The copy to {shown} didn’t go: {outcome.Error ?? "the provider gave no reason."}");
            }

            if (missing.Count > 0)
                said.Add($"Add {string.Join(" and ", missing)} on the Setup screen to get a copy that way too.");
            if (VoiceCount > 0)
                said.Add("For the calls, use “Call me and play it”.");

            CopyLine = said.Count == 0 ? "There was nowhere to send a copy." : string.Join(" ", said);
        }
        catch (Exception e)
        {
            Log.Failure("send.copy", e);
            CopyLine = "The copy could not be sent. Check the settings on the Setup screen, then try again.";
        }
        finally { CopyBusy = false; }
    }

    partial void OnSendViaChanged(SendVia value)
    {
        SaveDraft();
        Summarise();
    }

    private Core.Domain.Channel? Override => SendVia.Channel;

    /// <summary>The body as a recipient will read it: signed, once, here — so the
    /// preview, the length shown and what actually leaves are the same string.</summary>
    private string Signed => Signature.Compose(Body, store.Load().Signature);

    private void RefreshMessage()
    {
        var signature = Signature.Clean(store.Load().Signature);
        _signed = signature is not null;
        MessagePreview = Signed;
        SenderLine = signature is not null
            ? $"Signed — {signature.Split('\n')[0]}"
            : "Nobody has said who these messages are from. Write a signature on the Setup screen.";

        // Nothing typed is not a ten-character message; it is no message. Counting the
        // signature on its own reads as though something is already written.
        var segments = Signature.TextSegments(Signed);
        LengthLine = Body.Trim().Length == 0
            ? ""
            : segments <= 1
                ? $"{Signed.Length} characters — fits in one text message."
                : $"{Signed.Length} characters — sends as {segments} text segments, billed separately.";

        Summarise();
    }

    partial void OnSearchChanged(string value) => Refresh();
    partial void OnChannelChanged(string value) => Refresh();
    partial void OnBirthdayMonthChanged(string value) => Refresh();
    partial void OnMinAgeChanged(string value) => Refresh();
    partial void OnMaxAgeChanged(string value) => Refresh();
    private void OnGroupTicked()
    {
        if (_pickingGroups) return;
        GroupLabel = GroupName.Summary([.. TickedGroups.Select(g => g.Name)]);
        Refresh();
    }

    /// <summary>Ticks exactly these groups and nothing else, re-filtering once.</summary>
    private void TickGroups(IReadOnlySet<Guid> ids)
    {
        _pickingGroups = true;
        try { foreach (var pick in GroupPicks) pick.IsTicked = ids.Contains(pick.Id); }
        finally { _pickingGroups = false; }
        OnGroupTicked();
    }

    /// <summary>"Any group" inside the picker: unticks them all.</summary>
    [RelayCommand]
    private void AnyGroup() => TickGroups(new HashSet<Guid>());

    private async Task LoadGroupsAsync(AppDbContext db)
    {
        // A group still there stays ticked; one deleted since simply drops out.
        var keep = TickedGroups.Select(g => g.Id).ToHashSet();
        var groups = await new GroupService(db).ListAsync();
        _pickingGroups = true;
        try
        {
            GroupPicks = [.. groups.Select(g =>
                new GroupPick(g.Id, g.Name, g.Members, OnGroupTicked) { IsTicked = keep.Contains(g.Id) })];
        }
        finally { _pickingGroups = false; }
        GroupLabel = GroupName.Summary([.. TickedGroups.Select(g => g.Name)]);
    }

    /// <summary>Shows exactly this group with everyone in it ticked — what "Send a
    /// message" on the Groups screen promises. Other filters are cleared, since a
    /// search left over from last time would quietly drop some of the group.</summary>
    public void FocusGroup(Guid groupId)
    {
        ForgetFollowUp();
        _follows = null;
        ClearFilters();
        _deselected.Clear();
        SavingGroup = false;
        GroupStatus = "";
        TickGroups(new HashSet<Guid> { groupId });
    }

    /// <summary>Starts a new send from an earlier one: its words back in the boxes,
    /// everyone shown, and who is ticked depending on what it is for.
    ///
    /// <paramref name="retry"/> is "Try again" or "Send to the rest": only the people
    /// that send was for and did not reach are ticked, so retrying a thirty-person group
    /// stays thirty people. Otherwise it is "Send this to more people": everybody who
    /// does not already have it is ticked.
    ///
    /// Either way, people who may have it — their copy was with the provider when the
    /// send stopped — are left unticked and the screen says so. The filters are cleared
    /// as in <see cref="FocusGroup"/>: a search left over from last time would quietly
    /// hide some of the people this is for.</summary>
    public async Task FollowUpAsync(Guid batchId, bool retry = false)
    {
        EarlierSend? earlier;
        await using (var db = services.Db())
            earlier = await new MessageLogService(db).EarlierSendAsync(batchId);
        if (earlier is null) return;
        _follows = earlier;

        ClearFilters();
        SavingGroup = false;
        GroupStatus = "";
        Status = "";
        _deselected.Clear();

        var active = _all.Where(p => p.IsActive).Select(p => p.Id).ToHashSet();
        if (retry)
        {
            foreach (var person in _all.Where(p => !earlier.Missed.Contains(p.Id))) _deselected.Add(person.Id);
        }
        else
        {
            foreach (var id in earlier.AlreadyReceived) _deselected.Add(id);
            foreach (var id in earlier.MaybeReceived) _deselected.Add(id);
        }

        _filling = true;
        try
        {
            Subject = earlier.Subject ?? "";
            Body = FollowUp.Unsign(earlier.Body, store.Load().Signature);
        }
        finally { _filling = false; }
        SaveDraft();

        var maybe = earlier.MaybeReceived.Count(active.Contains);
        FollowUpMaybe = FollowUp.MaybeHaveIt(maybe);

        if (retry)
        {
            _leftOut = new HashSet<Guid>();
            _leftOutShown = 0;
            FollowUpLine = FollowUp.Retry(earlier.Missed.Count(active.Contains), earlier.At.LocalDateTime, DateTime.Now);
            FollowUpDetail = "Everybody else is still in the list below, just unticked. Tick anyone who should get it too.";
        }
        else
        {
            _leftOut = earlier.AlreadyReceived;
            var leftOut = _leftOutShown = _all.Count(p => p.IsActive && earlier.AlreadyReceived.Contains(p.Id));
            FollowUpLine = FollowUp.Describe(leftOut, earlier.At.LocalDateTime, DateTime.Now);
            FollowUpDetail = "They are still in the list below, just unticked. Tick anyone who should hear it again.";
        }

        Refresh();
        Log.Record("send.followup", Log.Details(
            ("batch", batchId), ("retry", retry), ("missed", earlier.Missed.Count), ("maybe", maybe)));
    }

    /// <summary>Puts back everybody the follow-up left out, for when the second send
    /// is meant for them too after all.</summary>
    [RelayCommand]
    private void TickLeftOut()
    {
        foreach (var id in _leftOut) _deselected.Remove(id);
        ForgetFollowUp();
        Refresh();
    }

    private void ForgetFollowUp()
    {
        _leftOut = new HashSet<Guid>();
        _leftOutShown = 0;
        FollowUpLine = "";
        FollowUpDetail = "";
        FollowUpMaybe = "";
    }

    /// <summary>Opens the box for naming a group. Typing a name that exists adds the
    /// ticked people to it, so there is one action for "new group" and "add to group".</summary>
    [RelayCommand]
    private void StartSavingGroup()
    {
        // Only one group ticked is a guess worth making: with two, neither name is
        // obviously the one meant, and with none there is nothing to guess from.
        NewGroupName = TickedGroups is [var only] ? only.Name : "";
        GroupStatus = "";
        SavingGroup = true;
    }

    [RelayCommand]
    private void CancelSavingGroup()
    {
        SavingGroup = false;
        GroupStatus = "";
    }

    [RelayCommand]
    private async Task SaveGroupAsync()
    {
        var name = GroupName.Clean(NewGroupName);
        if (name is null) { GroupStatus = "Give the group a name first, such as “Coaches”."; return; }

        var ticked = Rows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (ticked.Count == 0) { GroupStatus = "Tick the people who belong in it first."; return; }

        await using var db = services.Db();
        var saved = await new GroupService(db).SaveMembersAsync(name, ticked);
        Log.Record("group.save", Log.Details(
            ("group", saved.Group.Id), ("created", saved.Created), ("added", saved.Added)));

        _all = await new DirectoryService(db).RecipientsAsync();
        await LoadGroupsAsync(db);
        Refresh();

        SavingGroup = false;
        GroupStatus = saved switch
        {
            { Created: true } => $"Saved {Count(saved.Added)} as “{saved.Group.Name}”. Choose it from the group list next time.",
            { Added: 0 } => $"Everyone ticked was already in “{saved.Group.Name}”.",
            _ => $"Added {Count(saved.Added)} to “{saved.Group.Name}”, which now has {Count(saved.Group.Members)}.",
        };
    }

    private static string Count(int n) => n == 1 ? "1 person" : $"{n} people";

    [RelayCommand]
    private void SortBy(string key)
    {
        var chosen = key switch
        {
            "age" => AudienceSortKey.Age,
            "birthday" => AudienceSortKey.Birthday,
            "channel" => AudienceSortKey.Channel,
            _ => AudienceSortKey.Name,
        };
        _sort = _sort.Key == chosen ? _sort.Reversed() : new AudienceSort(chosen);
        Refresh();
    }

    [RelayCommand]
    private void ClearFilters()
    {
        Search = "";
        Channel = AnyChannel;
        BirthdayMonth = AnyMonth;
        MinAge = "";
        MaxAge = "";
        TickGroups(new HashSet<Guid>());
    }

    [RelayCommand]
    private void SelectAll()
    {
        // Ticking everyone undoes what the follow-up note describes, so it goes too.
        ForgetFollowUp();
        foreach (var row in Rows) { _deselected.Remove(row.Id); row.IsSelected = true; }
        Summarise();
    }

    [RelayCommand]
    private void SelectNone()
    {
        ForgetFollowUp();
        foreach (var row in Rows) { _deselected.Add(row.Id); row.IsSelected = false; }
        Summarise();
    }

    private AudienceFilter Filter()
    {
        var channel = Channel switch
        {
            "Email" => ChannelFilter.Is(Core.Domain.Channel.Email),
            "Text" => ChannelFilter.Is(Core.Domain.Channel.Text),
            "Phone call" => ChannelFilter.Is(Core.Domain.Channel.Voice),
            NoChannelChosen => ChannelFilter.NoneChosen,
            _ => ChannelFilter.Any,
        };

        var month = MonthOptions.ToList().IndexOf(BirthdayMonth);

        return new AudienceFilter
        {
            Search = string.IsNullOrWhiteSpace(Search) ? null : Search,
            Groups = TickedGroups.Select(g => g.Id).ToHashSet(),
            Channel = channel,
            BirthdayMonth = month > 0 ? month : null,
            MinAge = int.TryParse(MinAge.Trim(), out var min) ? min : null,
            MaxAge = int.TryParse(MaxAge.Trim(), out var max) ? max : null,
        };
    }

    private void Refresh()
    {
        if (!Loaded) return;

        RefreshColumns();
        var matching = Audience.Select(_all, Filter(), _sort);
        Rows.Clear();
        foreach (var person in matching)
            Rows.Add(new SendRow(person, Pick, SaveChannelsAsync) { IsSelected = !_deselected.Contains(person.Id) });

        MatchLine = $"{matching.Count} of {_all.Count(p => p.IsActive)} people match these filters.";
        Summarise();
    }

    private void Pick(Guid id, bool selected)
    {
        if (selected) _deselected.Remove(id); else _deselected.Add(id);
        Summarise();
    }

    /// <summary>The people ticked, carrying any channel changed on this screen so the
    /// summary and the send agree.</summary>
    private IReadOnlyList<Recipient> Chosen =>
        [.. Rows.Where(r => r.IsSelected).Select(r => r.Person with { PreferredChannels = r.Channels })];

    private async Task SaveChannelsAsync(Guid personId, ChannelSet channels)
    {
        await using var db = services.Db();
        await new DirectoryService(db).SetPreferredChannelsAsync(personId, channels);
        _all = [.. _all.Select(p => p.Id == personId ? p with { PreferredChannels = channels } : p)];
        Summarise();
    }

    // --- choosing channels for everybody ticked ---------------------------------------

    /// <summary>What the last "Choose how these people hear from you" did, and what
    /// each person had before it, for Undo.</summary>
    [ObservableProperty] private string _channelsLine = "";
    private IReadOnlyDictionary<Guid, ChannelSet>? _channelsBefore;

    public bool CanUndoChannels => _channelsBefore is { Count: > 0 };
    public bool HasChannelsLine => ChannelsLine.Length > 0;
    partial void OnChannelsLineChanged(string value) => OnPropertyChanged(nameof(HasChannelsLine));

    /// <summary>True when somebody ticked has no way of hearing from you chosen — when
    /// the button for choosing one for all of them is worth offering.</summary>
    [ObservableProperty] private bool _anyWithoutChannel;

    /// <summary>Chooses how every ticked person hears from you, by one rule. Pressed by
    /// the user, never done by an import.</summary>
    [RelayCommand]
    private async Task ChooseChannelsAsync(ChannelRuleChoice? choice)
    {
        if (choice is null) return;
        var ticked = Rows.Where(r => r.IsSelected).Select(r => r.Id).ToList();
        if (ticked.Count == 0) { ChannelsLine = "Tick the people to choose for first."; return; }

        try
        {
            await using var db = services.Db();
            var directory = new DirectoryService(db);
            var chosen = await directory.SetChannelsAsync(ticked, choice.Rule);
            _channelsBefore = chosen.Before;
            ChannelsLine = chosen.Description;
            Log.Record("channels.choose", Log.Details(
                ("rule", choice.Rule.ToString()), ("email", chosen.Email), ("text", chosen.Text), ("leftAlone", chosen.LeftAlone)));
            await ReloadPeopleAsync(db);
        }
        catch (Exception e)
        {
            Log.Failure("channels.choose", e);
            ChannelsLine = "That could not be saved, so nothing was changed. Try again, or choose beside each name.";
        }
        OnPropertyChanged(nameof(CanUndoChannels));
    }

    [RelayCommand]
    private async Task UndoChannelsAsync()
    {
        if (_channelsBefore is not { Count: > 0 } before) return;
        try
        {
            await using var db = services.Db();
            await new DirectoryService(db).RestoreChannelsAsync(before);
            ChannelsLine = "Put back how everybody was before.";
            Log.Record("channels.undo", Log.Details(("people", before.Count)));
            await ReloadPeopleAsync(db);
        }
        catch (Exception e)
        {
            Log.Failure("channels.undo", e);
            ChannelsLine = "That could not be undone. Change the channels beside each name instead.";
        }
        _channelsBefore = null;
        OnPropertyChanged(nameof(CanUndoChannels));
    }

    private async Task ReloadPeopleAsync(AppDbContext db)
    {
        _all = await new DirectoryService(db).RecipientsAsync();
        Refresh();
    }

    // --- what pressing Send would do ------------------------------------------------

    private void Summarise()
    {
        if (!Loaded) return;

        var chosen = Chosen;
        var summary = Audience.Summarise(chosen, Override);
        var emails = summary.Count(Core.Domain.Channel.Email);

        var plan = _plan = SendPlan.For(summary, new SendConditions
        {
            HasBody = Body.Trim().Length > 0,
            HasSubject = Subject.Trim().Length > 0,
            HasSignature = _signed,
            Blocked = IsBlocked ? "Texts cannot go out from this computer — see above." : null,
            NotSetUp = [.. BroadcastService.NotSetUp(_senders, chosen, Override).Select(u => (u.Channel, u.Messages))],
            SetUp = _senders.Where(s => s.Value.IsConfigured).Select(s => s.Key).ToHashSet(),
            TextsPaced = _paced,
            TextsCharged = _textsCharged,
            TextParts = Math.Max(1, Signature.TextSegments(Signed)),
            Quota = _quota?.After(_emailsSentRecently, emails),
            TextsLeftToday = _textsLeftToday,
        });

        EmailCount = emails;
        TextCount = summary.Count(Core.Domain.Channel.Text);
        VoiceCount = summary.Count(Core.Domain.Channel.Voice);
        SelectedLine = plan.SelectedLine;
        CostTotal = plan.CostTotal;
        CostLine = plan.CostLine;
        PaceLine = plan.PaceLine;
        UnreachableLine = plan.UnreachableLine;
        AnyUnreachable = summary.Unreachable.Count > 0;
        AnyWithoutChannel = chosen.Any(p => p.IsActive && p.PreferredChannels.IsEmpty);
        WarningLine = string.Join("\n", _relayWarning.Length > 0 ? [.. plan.Warnings, _relayWarning] : plan.Warnings);
        ConfirmTitle = plan.ConfirmTitle;
        ConfirmDetail = plan.ConfirmDetail;

        ShowQuota();

        // Whatever the confirmation said is out of date now.
        Confirming = false;

        WillReceive = summary.WillReceive;
        SendLabel = plan.SendLabel;
        RefreshCanSend();
    }

    /// <summary>Fills in the Gmail bar for the send as it currently stands.</summary>
    private void ShowQuota()
    {
        QuotaShown = _quota is not null;
        if (_quota is not { } quota) return;

        var use = quota.After(_emailsSentRecently, EmailCount);
        QuotaCount = use.Count();
        QuotaDetail = use.Describe();
        QuotaFill = use.Fill;
        QuotaAdvice = use.Advise();
        QuotaLoud = use.Pressure is not QuotaPressure.Fine;
    }

    /// <summary>Re-counts what has gone out in the last 24 hours. Cheap — one COUNT
    /// over an indexed column — so it runs on load and after each send rather than
    /// being cached and going stale while the window sits open.</summary>
    private async Task CountRecentEmailAsync(AppDbContext db)
    {
        _emailsSentRecently = await SendingHistory.EmailsSentRecentlyAsync(db, DateTimeOffset.UtcNow);
        ShowQuota();
    }

    /// <summary>Send. More than a handful of people and it asks first, in the window,
    /// saying what will happen; otherwise it goes.</summary>
    [RelayCommand]
    private async Task SendAsync()
    {
        CheckRoute();
        if (IsBlocked)
        {
            Log.Record("send.blocked", Log.Details(("reason", "route")));
            Status = BlockedReason;
            return;
        }

        Summarise();
        if (_plan is not { CanSend: true } plan || Sending) return;

        if (plan.NeedsConfirmation)
        {
            Confirming = true;
            Log.Record("send.confirm", Log.Details(("people", plan.Audience.Chosen)));
            return;
        }

        await GoAsync();
    }

    [RelayCommand]
    private async Task ConfirmSendAsync()
    {
        if (!Confirming) return;
        Confirming = false;
        await GoAsync();
    }

    [RelayCommand]
    private void GoBack()
    {
        Confirming = false;
        Log.Record("send.confirm-declined");
    }

    /// <summary>Hands the send to the session, which outlives this screen.</summary>
    private async Task GoAsync()
    {
        var chosen = Chosen;
        if (chosen.Count == 0 || string.IsNullOrWhiteSpace(Body) || Sending) return;

        var settings = store.Load();
        var sent = new Draft(Subject, Body, Override);
        Status = "";
        CopyLine = "";

        Log.Record("send.start", Log.Details(
            ("chosen", chosen.Count), ("email", EmailCount), ("text", TextCount), ("voice", VoiceCount),
            ("via", Override?.ToWire() ?? "preference"),
            ("textVia", settings.TextVia.ToString()),
            ("voiceMode", HasRecording ? "recording" : SpeakAloud ? "spoken" : "none"),
            ("body", Redact.Text(Signed)), ("subject", Redact.Text(Subject))));

        var list = services.DatabasePath;
        var follows = _follows is { } earlier
                      && earlier.Body == Signed
                      && (earlier.Subject ?? "") == (string.IsNullOrWhiteSpace(Subject) ? "" : Subject)
            ? earlier.Id
            : (Guid?)null;
        var started = await Session.SendAsync(new SendRequest(
            Subject, Signed, Describe(chosen.Count), chosen, Override,
            HasRecording ? RecordingUrl : null, SpeakAloud, follows));
        if (!started) return;
        _follows = null;

        // Gone, or as much of it as was going to: the draft has done its job, unless
        // somebody has started writing the next one meanwhile.
        if (list is not null && Session.LastEnd is SendEnd.Finished)
            _drafts.ClearIfStill(list, sent);

        try
        {
            await using var db = services.Db();
            await CountRecentEmailAsync(db);
        }
        catch (Exception e) { Log.Failure("send.recount", e); }

        ForgetFollowUp();
        Summarise();
    }

    /// <summary>"see who on Sent messages".</summary>
    [RelayCommand]
    private async Task ShowSentAsync()
    {
        if (_showSent is not null) await _showSent();
    }

    public bool CanShowSent => _showSent is not null;

    private string Describe(int count) => AudienceDescription.Describe(
        count,
        [.. TickedGroups.Select(g => g.Name)],
        Channel != AnyChannel ? Channel : null,
        BirthdayMonth != AnyMonth ? BirthdayMonth : null,
        MinAge, MaxAge, Search);
}
