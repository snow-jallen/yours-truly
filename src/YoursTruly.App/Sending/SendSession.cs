using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App.Sending;

/// <summary>One send, as the Send screen hands it over: everything the send needs and
/// nothing it would have to look up again. <paramref name="Follows"/> is the earlier
/// send of this same message that this one finishes, when it does.</summary>
public sealed record SendRequest(
    string Subject,
    string Body,
    string AudienceDescription,
    IReadOnlyList<Recipient> Chosen,
    Channel? Via,
    string? RecordingUrl,
    bool SpeakAloud,
    Guid? Follows = null);

/// <summary>How the last send ended.</summary>
public enum SendEnd { Finished, Stopped, BrokeOff }

/// <summary>The send that is running, held by the window rather than by the Send screen.
///
/// A send of four hundred texts takes the best part of an hour, and the screen it
/// started on is not a safe place to keep it: moving to another screen, or opening
/// another list, builds the screens again, and a send that belonged to the old one was
/// left running with nobody watching it and nothing stopping a second one starting
/// beside it. This lives as long as the window, so there is exactly one send at a time,
/// the rail can say how far it has got from any screen, the window can ask before
/// closing on it, and an update waits for it.
///
/// <paramref name="senders"/> and <paramref name="wait"/> are for the tests, which
/// should neither reach a provider nor sleep.</summary>
public sealed partial class SendSession(
    AppServices services,
    ISettingsStore store,
    Func<AppSettings, IReadOnlyDictionary<Channel, IMessageSender>>? senders = null,
    Func<TimeSpan, CancellationToken, Task>? wait = null) : ObservableObject
{
    private readonly Func<AppSettings, IReadOnlyDictionary<Channel, IMessageSender>> _senders =
        senders ?? (settings => MessageSenders.For(settings));

    private CancellationTokenSource? _stop;
    private Task _running = Task.CompletedTask;

    /// <summary>The senders a send would use with these settings — also what the Send
    /// screen asks which channels are set up, and what "Send me a copy" sends through.</summary>
    public IReadOnlyDictionary<Channel, IMessageSender> SendersFor(AppSettings settings) => _senders(settings);

    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(StopCommand))] private bool _isSending;
    [ObservableProperty] private bool _stopping;
    [ObservableProperty] private int _done;
    [ObservableProperty] private int _total;

    /// <summary>"Sending… 112 of 427. Next text in 6 seconds — …". Changes every few
    /// seconds while texts wait, so it is not the line a screen reader announces.</summary>
    [ObservableProperty] private string _progressLine = "";

    /// <summary>"112 of 427 sent", changed only when another person is done — the line a
    /// screen reader reads out. The countdown would be read out every second.</summary>
    [ObservableProperty] private string _announcement = "";

    /// <summary>What the rail says while a send is running, from any screen.</summary>
    [ObservableProperty] private string _railLine = "";

    /// <summary>How the last send ended, until the next one starts.</summary>
    [ObservableProperty] private string _resultLine = "";
    [ObservableProperty] private Tone _resultTone = Tone.Plain;

    /// <summary>How the last send ended; null before there has been one.</summary>
    [ObservableProperty] private SendEnd? _lastEnd;

    /// <summary>The record of the last send, for "see who on Sent messages".</summary>
    [ObservableProperty] private Guid? _lastBatch;

    public bool HasResult => ResultLine.Length > 0 && !IsSending;
    public bool ResultIsGood => HasResult && ResultTone is Tone.Good;
    public bool ResultIsWarn => HasResult && ResultTone is Tone.Warn;
    public bool ResultIsCrit => HasResult && ResultTone is Tone.Crit;

    partial void OnResultLineChanged(string value) => RefreshResult();
    partial void OnResultToneChanged(Tone value) => RefreshResult();
    partial void OnIsSendingChanged(bool value) => RefreshResult();

    private void RefreshResult()
    {
        foreach (var name in (string[])[nameof(HasResult), nameof(ResultIsGood), nameof(ResultIsWarn), nameof(ResultIsCrit)])
            OnPropertyChanged(name);
    }

    partial void OnDoneChanged(int value) => Count();
    partial void OnTotalChanged(int value) => Count();

    private void Count()
    {
        Announcement = IsSending ? $"{Done} of {Total} sent" : "";
        RailLine = IsSending ? $"Sending {Done} of {Total}…" : "";
    }

    /// <summary>People the running send has not got to yet.</summary>
    public int Left => Math.Max(0, Total - Done);

    /// <summary>Waits for the running send, if there is one, to finish — after
    /// <see cref="Stop"/>, for its last records to be written.</summary>
    public Task Finished => _running;

    /// <summary>Sends, unless a send is already running — in which case nothing happens
    /// and the answer is false. There is one send at a time, whichever screen asked.</summary>
    public async Task<bool> SendAsync(SendRequest request)
    {
        if (IsSending) return false;

        var done = new TaskCompletionSource();
        _running = done.Task;
        _stop = new CancellationTokenSource();
        ResultLine = "";
        ResultTone = Tone.Plain;
        LastEnd = null;
        Stopping = false;
        IsSending = true;
        Total = request.Chosen.Count;
        Done = 0;
        Count();
        ProgressLine = $"Starting… 0 of {Total}.";

        try
        {
            await RunAsync(request, _stop.Token);
        }
        catch (Exception e)
        {
            // Before anything was written: the list would not open, or the settings
            // would not load. Nobody was sent anything, and the screen says so.
            Log.Failure("send.not-started", e);
            (ResultLine, ResultTone) = SendResult.BrokeOff(null);
            LastEnd = SendEnd.BrokeOff;
        }
        finally
        {
            IsSending = false;
            Stopping = false;
            Count();
            ProgressLine = "";
            _stop.Dispose();
            _stop = null;
            done.SetResult();
        }

        return true;
    }

    private async Task RunAsync(SendRequest request, CancellationToken stop)
    {
        var settings = store.Load();
        await using var db = services.Db();
        var service = new BroadcastService(db, _senders(settings), wait, paceTexts: settings.TextVia.NeedsPacing());
        var progress = new OnTheSpot(p =>
        {
            Done = p.Done;
            ProgressLine = p.NextTextIn is { } gap
                ? $"Sending… {p.Done} of {p.Total}. Next text in {Math.Ceiling(gap.TotalSeconds):0} seconds — they go out a few seconds apart so your number is not flagged as spam."
                : $"Sending… {p.Done} of {p.Total}.";
        });

        try
        {
            var batch = await service.SendAsync(
                request.Subject, request.Body, request.AudienceDescription, request.Chosen,
                progress, request.Via, request.RecordingUrl, request.SpeakAloud, request.Follows, stop);

            LastBatch = batch.Id;
            var tally = await new MessageLogService(db).TallyAsync(batch.Id);
            (ResultLine, ResultTone) = SendResult.Finished(tally ?? new SendTally(0, 0, request.Chosen.Count, 0, 0, 0));
            LastEnd = SendEnd.Finished;
            Log.Record("send.done", Log.Details(
                ("batch", batch.Id), ("sent", tally?.MessagesSent), ("failed", tally?.Failed),
                ("leftOut", tally?.LeftOut), ("maybe", tally?.MaybeSent)));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            var tally = await TallyOfAsync(db);
            (ResultLine, ResultTone) = SendResult.Stopped(tally ?? new SendTally(0, 0, request.Chosen.Count, 0, 0, 0));
            LastEnd = SendEnd.Stopped;
            Log.Record("send.cancelled", Log.Details(("batch", LastBatch), ("reached", tally?.PeopleReached)));
        }
        catch (Exception e)
        {
            // The words of the exception are for whoever helps, not for the screen:
            // they are a provider's or a library's, and say nothing the user can act on.
            Log.Failure("send.broke-off", e);
            SendTally? tally = null;
            try { tally = await TallyOfAsync(db); }
            catch (Exception again) { Log.Failure("send.tally", again); }
            (ResultLine, ResultTone) = SendResult.BrokeOff(tally);
            LastEnd = SendEnd.BrokeOff;
        }
    }

    /// <summary>The batch this context wrote, counted — for a send that threw before
    /// handing its batch back.</summary>
    private async Task<SendTally?> TallyOfAsync(AppDbContext db)
    {
        var batch = db.MessageBatches.Local.FirstOrDefault();
        if (batch is null) return null;
        LastBatch = batch.Id;
        return await new MessageLogService(db).TallyAsync(batch.Id);
    }

    /// <summary>Stops the running send after the message in hand. Everybody not yet
    /// reached is written down as not sent, so "Send to the rest" can finish it.</summary>
    [RelayCommand(CanExecute = nameof(IsSending))]
    public void Stop()
    {
        if (!IsSending || _stop is null) return;
        Stopping = true;
        ProgressLine = "Stopping after the message being sent now…";
        Log.Record("send.stop", Log.Details(("done", Done), ("of", Total)));
        _stop.Cancel();
    }
}

/// <summary>Reports where the send is, on the send's own thread, as it happens.
/// <see cref="Progress{T}"/> posts each report to be run later, so the count on screen
/// could trail the send and the last report could land after it had finished.</summary>
internal sealed class OnTheSpot(Action<BroadcastProgress> report) : IProgress<BroadcastProgress>
{
    public void Report(BroadcastProgress value) => report(value);
}
