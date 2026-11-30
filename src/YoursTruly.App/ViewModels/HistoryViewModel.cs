using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Data;

namespace YoursTruly.App.ViewModels;

public sealed partial class SentBatchRow(SentBatch batch, Func<SentBatchRow, Task> open) : ObservableObject
{
    public SentBatch Batch { get; } = batch;
    public string When => Batch.When;
    public string Headline => Batch.Headline;
    public string Audience => Batch.Audience;
    public string Outcome => Batch.Outcome;
    public bool AnyTrouble => Batch.AnyTrouble;

    [ObservableProperty] private bool _isSelected;

    [RelayCommand] private Task Open() => open(this);
}

public sealed partial class HistoryViewModel(
    AppServices services,
    IClipboardWriter clipboard,
    Func<Guid, Task>? sendToMore = null,
    Func<Guid, Task>? tryAgain = null) : ObservableObject
{
    private List<SentDelivery> _allDeliveries = [];

    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isEmpty = true;
    [ObservableProperty] private SentBatchRow? _selected;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _detailHeadline = "";
    [ObservableProperty] private string _detailBody = "";
    [ObservableProperty] private string _copyStatus = "";
    [ObservableProperty] private bool _copyFailed;

    public ObservableCollection<SentBatchRow> Batches { get; } = [];
    public ObservableCollection<SentDelivery> Deliveries { get; } = [];

    public bool HasSelection => Selected is not null;

    /// <summary>"Try the 5 that didn't go again", or "Send to the rest" for a send that
    /// stopped part way. Empty — and the button hidden — when everybody has it.</summary>
    public string RetryLabel => Selected?.Batch.RetryLabel ?? "";
    public bool CanRetry => tryAgain is not null && RetryLabel.Length > 0;

    /// <summary>"Stopped part way — 112 of 427 sent", over the people, in amber.</summary>
    public string StoppedLine => Selected?.Batch is { Interrupted: true } b ? b.Outcome : "";
    public bool IsStopped => StoppedLine.Length > 0;

    partial void OnSelectedChanged(SentBatchRow? value)
    {
        foreach (var name in (string[])[nameof(HasSelection), nameof(RetryLabel), nameof(CanRetry), nameof(StoppedLine), nameof(IsStopped)])
            OnPropertyChanged(name);
    }

    partial void OnSearchChanged(string value) => ShowDeliveries();

    public async Task LoadAsync()
    {
        await using var db = services.Db();
        var batches = await new MessageLogService(db).RecentAsync();

        Batches.Clear();
        foreach (var batch in batches) Batches.Add(new SentBatchRow(batch, SelectAsync));

        IsEmpty = Batches.Count == 0;
        Summary = Batches.Count switch
        {
            0 => "Nothing has been sent yet. Every message will be listed here afterwards, with what happened to each person's copy.",
            1 => $"1 message, sent to {People(Batches[0].Batch.People)}.",
            _ => $"{Batches.Count} messages sent.",
        };

        if (Batches.Count > 0) await SelectAsync(Batches[0]);
        else { Selected = null; Deliveries.Clear(); }
    }

    private static string People(int n) => n == 1 ? "1 person" : $"{n} people";

    private async Task SelectAsync(SentBatchRow row)
    {
        foreach (var other in Batches) other.IsSelected = ReferenceEquals(other, row);
        Selected = row;
        CopyStatus = "";
        DetailHeadline = row.Batch.Headline;
        DetailBody = row.Batch.Body;

        await using var db = services.Db();
        _allDeliveries = await new MessageLogService(db).DeliveriesAsync(row.Batch.Id);
        ShowDeliveries();
    }

    private void ShowDeliveries()
    {
        var term = Search.Trim();
        Deliveries.Clear();

        foreach (var delivery in _allDeliveries)
        {
            if (term.Length > 0
                && !delivery.PersonName.Contains(term, StringComparison.OrdinalIgnoreCase)
                && !delivery.AddressForDisplay.Contains(term, StringComparison.OrdinalIgnoreCase))
                continue;

            Deliveries.Add(delivery);
        }
    }

    public bool CanSendToMore => sendToMore is not null;

    /// <summary>The same message again, to people this send did not include. Opens Send
    /// with the words filled in and the people who already have it unticked; nothing
    /// goes until the user presses Send there.</summary>
    [RelayCommand]
    private async Task SendToMoreAsync()
    {
        if (Selected is null || sendToMore is null) return;
        Log.Record("history.followup", Log.Details(("batch", Selected.Batch.Id)));
        await sendToMore(Selected.Batch.Id);
    }

    /// <summary>The same message again, to the people this send was for and did not
    /// reach — and nobody else.</summary>
    [RelayCommand]
    private async Task TryAgainAsync()
    {
        if (Selected is null || tryAgain is null) return;
        Log.Record("history.retry", Log.Details(("batch", Selected.Batch.Id), ("missed", Selected.Batch.PeopleMissed)));
        await tryAgain(Selected.Batch.Id);
    }

    /// <summary>The whole record of one send, for pasting into a report or an e-mail to
    /// somebody who wants to know who was told.</summary>
    [RelayCommand]
    private async Task CopyAsync()
    {
        if (Selected is null) return;

        try
        {
            await using var db = services.Db();
            await clipboard.CopyAsync(await new MessageLogService(db).AsTextAsync(Selected.Batch.Id));
            CopyFailed = false;
            CopyStatus = "Copied — paste it wherever you need it.";
        }
        catch (Exception e)
        {
            Log.Failure("history.copy", e);
            CopyFailed = true;
            CopyStatus = "That could not be copied. Try again, or close other programs that may be using the clipboard.";
        }
    }
}
