using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Data;

namespace YoursTruly.App.ViewModels;

public sealed partial class CorrectionRow : ObservableObject
{
    private readonly Func<CorrectionRow, Task> _markCopiedBack;
    private readonly Func<string, Task> _copy;

    public CorrectionRow(Correction correction, Func<CorrectionRow, Task> markCopiedBack, Func<string, Task> copy)
    {
        Correction = correction;
        _markCopiedBack = markCopiedBack;
        _copy = copy;
    }

    public Correction Correction { get; }
    public string PersonName => Correction.PersonName;
    public string KindLabel => Correction.KindLabel;
    public string Value => Correction.Value;
    public string AddedOn => Correction.AddedOn.ToString("d MMM");

    // Named for the row, so a screen reader is not left with "Copy, Copy, Copy".
    public string CopyLabel => $"Copy {KindLabel.ToLowerInvariant()} for {PersonName}";
    public string DoneLabel => $"I've put {PersonName}'s {KindLabel.ToLowerInvariant()} back";

    [RelayCommand] private Task Copy() => _copy(Correction.Value);
    [RelayCommand] private Task Done() => _markCopiedBack(this);
}

/// <summary>What has changed here since the last import: the details typed into the app
/// that the file it was imported from does not carry.
///
/// This is the answer to "what does the app know that my list doesn't?", and it exists
/// because the app deliberately never writes a correction over what a file said — it
/// records it alongside, which is what makes it survive every future import and what
/// leaves it visible here until the two agree.</summary>
public sealed partial class ChangesViewModel(AppServices services, IClipboardWriter clipboard)
    : ObservableObject
{
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _isEmpty;

    /// <summary>What was just done, with a way to take it back: a tick-off is one click,
    /// so it is one click to undo for a few seconds afterwards.</summary>
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _canUndo;

    private CorrectionRow? _lastDone;
    private CancellationTokenSource? _undoWindow;

    /// <summary>How long Undo stays offered. A field rather than a constant so tests
    /// need not wait for it.</summary>
    public TimeSpan UndoFor { get; init; } = TimeSpan.FromSeconds(5);

    public ObservableCollection<CorrectionRow> Rows { get; } = [];

    public async Task LoadAsync()
    {
        await using var db = services.Db();
        var corrections = await new DirectoryService(db).CorrectionsAsync();

        Rows.Clear();
        foreach (var correction in corrections)
            Rows.Add(new CorrectionRow(correction, MarkCopiedBackAsync, CopyAsync));

        IsEmpty = Rows.Count == 0;
        Summary = Rows.Count switch
        {
            0 => "Nothing has changed since your last import. Everything Yours Truly holds came out of a file.",
            1 => "1 detail here that your file does not have.",
            _ => $"{Rows.Count} details here that your file does not have.",
        };
    }

    [RelayCommand]
    private async Task CopyAll()
    {
        var lines = Rows.Select(r => $"{r.PersonName}\t{r.KindLabel}\t{r.Value}");
        try
        {
            await clipboard.CopyAsync(string.Join(Environment.NewLine, lines));
            Status = $"Copied {Rows.Count} {(Rows.Count == 1 ? "line" : "lines")}. Paste them wherever your list comes from.";
        }
        catch (Exception e)
        {
            Log.Failure("changes.copy", e);
            Status = "That could not be copied. Try again, or copy each one with its own button.";
        }
        Log.Record("changes.copied", Log.Details(("rows", Rows.Count)));
    }

    private async Task CopyAsync(string value)
    {
        try
        {
            await clipboard.CopyAsync(value);
            Status = "Copied.";
        }
        catch (Exception e)
        {
            Log.Failure("changes.copy", e);
            Status = "That could not be copied. Try again.";
        }
    }

    private async Task MarkCopiedBackAsync(CorrectionRow row)
    {
        try
        {
            await using (var db = services.Db())
                await new DirectoryService(db).MarkCopiedBackAsync(row.Correction.ContactPointId, AppServices.Today);
        }
        catch (Exception e)
        {
            Log.Failure("changes.done", e);
            Status = "That could not be ticked off, so it is still here. Try again; if it keeps happening, copy the log from Setup.";
            return;
        }

        Log.Record("changes.done");
        _lastDone = row;
        Status = $"Ticked off {row.PersonName}'s {row.KindLabel.ToLowerInvariant()}.";
        CanUndo = true;
        await LoadAsync();
        _ = CloseUndoLaterAsync();
    }

    private async Task CloseUndoLaterAsync()
    {
        _undoWindow?.Cancel();
        var window = _undoWindow = new CancellationTokenSource();
        try { await Task.Delay(UndoFor, window.Token); }
        catch (OperationCanceledException) { return; }
        CanUndo = false;
        _lastDone = null;
    }

    /// <summary>Puts the last one ticked off back on the list.</summary>
    [RelayCommand]
    private async Task UndoAsync()
    {
        if (_lastDone is not { } row) return;
        _undoWindow?.Cancel();
        CanUndo = false;
        _lastDone = null;
        try
        {
            await using (var db = services.Db())
                await new DirectoryService(db).UnmarkCopiedBackAsync(row.Correction.ContactPointId);
        }
        catch (Exception e)
        {
            Log.Failure("changes.undo", e);
            Status = "That could not be undone. The detail itself is unchanged; it is only off this list.";
            return;
        }
        Log.Record("changes.undone");
        Status = $"{row.PersonName}'s {row.KindLabel.ToLowerInvariant()} is back on the list.";
        await LoadAsync();
    }
}
