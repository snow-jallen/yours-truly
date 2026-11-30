using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Import;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App.ViewModels;

/// <summary>One answer in a column's drop-down. A record rather than the bare enum so
/// the list can show "Don't import" where the code says <c>Ignore</c>.</summary>
public sealed record FieldChoice(ImportField Field)
{
    public string Label => Field.Label();

    public override string ToString() => Label;

    public static readonly IReadOnlyList<FieldChoice> All =
        [.. ImportFields.All.Select(f => new FieldChoice(f))];

    public static FieldChoice Of(ImportField field) => All.First(c => c.Field == field);
}

/// <summary>One column of the file, and what it is being imported as.</summary>
public sealed partial class ColumnRow : ObservableObject
{
    private readonly Action _changed;

    public ColumnRow(int index, string heading, ImportField field, string sample, Action changed)
    {
        Index = index;
        Heading = heading.Length > 0 ? heading : $"Column {index + 1}";
        Sample = sample;
        _changed = changed;
        _choice = FieldChoice.Of(field);
    }

    public int Index { get; }
    public string Heading { get; }

    /// <summary>What a screen reader says for this column's drop-down.</summary>
    public string ChoiceLabel => $"Import {Heading} as";

    /// <summary>The first few values in this column, so the choice is made against what
    /// is actually in it rather than against what the heading claims.</summary>
    public string Sample { get; }

    public IReadOnlyList<FieldChoice> Choices => FieldChoice.All;

    [ObservableProperty] private FieldChoice _choice;

    partial void OnChoiceChanged(FieldChoice value) => _changed();
}

/// <summary>An import that has landed and can be taken back: the list it went into and
/// the copy of that list taken just before. Kept on <see cref="AppServices"/> so the
/// People screen, where the user is put back, can offer it.</summary>
public sealed record ImportUndo(string ListPath, string ListName, string BackupPath, string FileName);

/// <summary>Opening a file of people: what the app made of its columns, what that
/// would change, and the button that does it.
///
/// There is no entry for this on the rail. It is reached from the People screen,
/// because importing is something you do to the list of people rather than a place you
/// go, and it hands the user back to People as soon as it has finished.</summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly IFilePicker _picker;
    private readonly ISettingsStore _store;
    private readonly Action<string, string> _opened;
    private readonly Func<Task> _cancelled;

    private ContactSheet? _sheet;

    /// <summary>The plan, the column choices it was worked out from, the list it was
    /// worked out against, and whether the user has said yes to its marking most of that
    /// list as gone. Kept together: applying a plan with whatever the drop-downs say now,
    /// rather than what they said when it was made, is how a column changed mid-plan
    /// could import the wrong thing — and a "yes" given about one list, carried over to
    /// another, is how most of the second could be marked gone without being asked.</summary>
    private Planned? _planned;

    private sealed record Planned(ImportPlan Plan, ImportMapping Mapping, string TargetPath, bool Confirmed = false);

    private Planned? Plan
    {
        get => _planned;
        set
        {
            _planned = value;
            DeactivationConfirmed = value?.Confirmed ?? false;
            OnPropertyChanged(nameof(IsReady));
        }
    }

    /// <summary>Bumped by every replan. Only the newest one is allowed to touch the
    /// screen, so two in flight cannot interleave their rows or leave the older answer.</summary>
    private int _planVersion;

    private CancellationTokenSource? _reading;

    public ImportViewModel(
        AppServices services, IFilePicker picker, ISettingsStore store,
        Action<string, string> opened, Func<Task> cancelled)
    {
        _services = services;
        _picker = picker;
        _store = store;
        _opened = opened;
        _cancelled = cancelled;

        var settings = store.Load();
        _targets = ListChoice.Options(settings, services.DatabasePath);
        _target = ListChoice.Find(_targets, services.DatabasePath) ?? _targets.FirstOrDefault();
    }

    // --- where these people are going ------------------------------------------------

    /// <summary>Which list this import writes into: the one already open, one opened
    /// before, or a new file somewhere the user picks.
    ///
    /// This lives here rather than in a setting because it is genuinely a decision per
    /// import. An updated roster goes back into the list it came from; a second,
    /// different set of people — the neighbours on top of the soccer team — belongs in
    /// a file of its own, where an import of one can never mark the other as gone.</summary>
    [ObservableProperty] private IReadOnlyList<ListChoice> _targets;

    [ObservableProperty] private ListChoice? _target;

    public string TargetPath => Target?.Path ?? "";

    public bool HasTarget => Target is not null;

    public bool HasNoTargets => Targets.Count == 0;

    partial void OnTargetChanged(ListChoice? value)
    {
        OnPropertyChanged(nameof(TargetPath));
        OnPropertyChanged(nameof(HasTarget));
        OnPropertyChanged(nameof(IsReady));
        Replan();
    }

    partial void OnTargetsChanged(IReadOnlyList<ListChoice> value) =>
        OnPropertyChanged(nameof(HasNoTargets));

    /// <summary>"spring-roster.pdf" suggests "spring-roster.db" — the file is named after
    /// what it holds, rather than "My list.db".</summary>
    public static string SuggestedListName(string importedFile)
    {
        var stem = Path.GetFileNameWithoutExtension(importedFile).Trim();
        return stem.Length == 0 ? IDatabasePicker.PlainName : stem + ".db";
    }

    /// <summary>Starts a list somewhere the user chooses. Nothing is written until they
    /// press Import, so picking a place here is not yet a commitment.</summary>
    [RelayCommand]
    private async Task NewListAsync()
    {
        if (_picker is not IDatabasePicker databases) return;
        var suggested = SuggestedListName(FileName);
        if (await databases.PickNewAsync(suggested) is not { } path) return;
        Aim(path);
    }

    /// <summary>Points at a list that already exists — one made on another computer,
    /// say, or one Yours Truly has not been shown before.</summary>
    [RelayCommand]
    private async Task ExistingListAsync()
    {
        if (_picker is not IDatabasePicker databases) return;
        if (await databases.PickExistingAsync() is not { } path) return;
        Aim(path);
    }

    private void Aim(string path)
    {
        var chosen = ListChoice.Find(Targets, path)
                     ?? new ListChoice(SavedList.NameFor(path), path);
        if (!Targets.Any(t => ListChoice.Same(t.Path, path))) Targets = [.. Targets, chosen];
        Target = chosen;
    }

    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private string _fileDetail = "";
    [ObservableProperty] private bool _hasFile;
    [ObservableProperty] private bool _busy;
    /// <summary>True while a file is being read, which for a long PDF is long enough to
    /// want a way out.</summary>
    [ObservableProperty] private bool _isReading;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _failed;

    /// <summary>True while the numbers below are being worked out again. Import waits:
    /// the plan it would apply belongs to the choices from before.</summary>
    [ObservableProperty] private bool _replanning;

    partial void OnReplanningChanged(bool value) => OnPropertyChanged(nameof(IsReady));

    /// <summary>What to say about how the file had to be read, or empty when it was an
    /// ordinary table that named its own columns. In the other two shapes the columns
    /// below are the app's invention rather than the file's, and that changes how much
    /// they should be trusted.</summary>
    [ObservableProperty] private string _shapeNote = "";

    public bool GuessedColumns => ShapeNote.Length > 0;

    partial void OnShapeNoteChanged(string value) => OnPropertyChanged(nameof(GuessedColumns));

    /// <summary>Whether people already here but missing from this file are marked as no
    /// longer listed. On, because that is what importing an up-to-date list means — and
    /// off for anyone adding a second list to the same file.</summary>
    [ObservableProperty] private bool _markMissingInactive = true;

    [ObservableProperty] private int _inFile;
    [ObservableProperty] private int _added;
    [ObservableProperty] private int _updated;
    [ObservableProperty] private int _deactivated;
    [ObservableProperty] private int _unchanged;
    [ObservableProperty] private string _mappingProblem = "";
    [ObservableProperty] private string _groupLine = "";

    /// <summary>"No longer listed" in red only when somebody would be; a red nought
    /// reads as an alarm about nothing.</summary>
    public bool AnyDeactivated => Deactivated > 0;
    partial void OnDeactivatedChanged(int value) => OnPropertyChanged(nameof(AnyDeactivated));

    /// <summary>What the file could reach but could not name. Said on screen whenever
    /// it is not zero, because the alternative — importing the people it managed and
    /// saying nothing about the rest — is how a misread file used to get through.</summary>
    [ObservableProperty] private string _namelessNote = "";

    public bool HasNamelessNote => NamelessNote.Length > 0;

    partial void OnNamelessNoteChanged(string value)
    {
        OnPropertyChanged(nameof(HasNamelessNote));
        OnPropertyChanged(nameof(IsReady));
    }

    // --- what else the plan has to say ------------------------------------------------

    /// <summary>People left alone because their name belongs to more than one person.</summary>
    [ObservableProperty] private string _ambiguousNote = "";
    public bool HasAmbiguousNote => AmbiguousNote.Length > 0;
    partial void OnAmbiguousNoteChanged(string value) => OnPropertyChanged(nameof(HasAmbiguousNote));

    /// <summary>"Maybe the same person: Jane Smith → Jane Doe (same e-mail address)".</summary>
    [ObservableProperty] private IReadOnlyList<string> _renameNotes = [];
    public bool HasRenameNotes => RenameNotes.Count > 0;
    partial void OnRenameNotesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(HasRenameNotes));

    /// <summary>Cells that could not be read, several e-mails in one, rows merged.</summary>
    [ObservableProperty] private IReadOnlyList<string> _readNotes = [];
    public bool HasReadNotes => ReadNotes.Count > 0;
    partial void OnReadNotesChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(HasReadNotes));

    /// <summary>Set when this file would mark most of the list as no longer listed —
    /// far more often the wrong file than a real departure, so it is asked about first.</summary>
    [ObservableProperty] private string _deactivationQuestion = "";
    public bool AskingAboutDeactivation => DeactivationQuestion.Length > 0;

    partial void OnDeactivationQuestionChanged(string value)
    {
        OnPropertyChanged(nameof(AskingAboutDeactivation));
        OnPropertyChanged(nameof(IsReady));
    }

    /// <summary>The answer to <see cref="DeactivationQuestion"/>: yes, it is the whole list.</summary>
    [ObservableProperty] private bool _deactivationConfirmed;

    partial void OnDeactivationConfirmedChanged(bool value) => OnPropertyChanged(nameof(IsReady));

    /// <summary>Set when so much of the file came back nameless that the read itself is
    /// in doubt. A few missing names is a fact about the file; most of them missing is
    /// a fact about the app, and importing the remainder would quietly throw away
    /// everybody else.</summary>
    [ObservableProperty] private bool _readLooksWrong;

    partial void OnReadLooksWrongChanged(bool value) => OnPropertyChanged(nameof(IsReady));

    /// <summary>Whether the Import button does anything. Every condition here has to
    /// tell the screen when it changes — a stale IsReady is a disabled button with
    /// nothing on screen explaining why, which is the worst way for this to fail. See
    /// OnTargetChanged, which once forgot.</summary>
    public bool IsReady => MappingProblem.Length == 0 && HasFile && HasTarget && !ReadLooksWrong
                           && !Replanning && _planned is not null
                           && (!AskingAboutDeactivation || DeactivationConfirmed);

    partial void OnMappingProblemChanged(string value) => OnPropertyChanged(nameof(IsReady));
    partial void OnHasFileChanged(bool value) => OnPropertyChanged(nameof(IsReady));

    partial void OnMarkMissingInactiveChanged(bool value) => Replan();

    /// <summary>"Yes, mark them no longer listed" — about the plan on screen, and only
    /// that one. Any new plan asks again.</summary>
    [RelayCommand]
    private void ConfirmDeactivation()
    {
        if (_planned is { } planned) Plan = planned with { Confirmed = true };
    }

    /// <summary>"No — it's a second list, leave them alone": the same as unticking
    /// "mark anyone missing", which is what it means.</summary>
    [RelayCommand]
    private void LeaveThemAlone() => MarkMissingInactive = false;

    public ObservableCollection<ColumnRow> Columns { get; } = [];
    public ObservableCollection<ChangeRow> Changes { get; } = [];

    /// <summary>Opens the file picker. Called by the People screen's button as well as
    /// by this screen's own, so choosing another file does not mean going back.</summary>
    [RelayCommand]
    public async Task ChooseFileAsync()
    {
        var path = await _picker.PickPdfAsync();
        if (path is null) return;
        await LoadAsync(path);
    }

    /// <summary>Stops a long read. Nothing has been written, so stopping is free.</summary>
    [RelayCommand]
    private void StopReading() => _reading?.Cancel();

    private static bool IsSpreadsheet(string fileName) =>
        Path.GetExtension(fileName).ToLowerInvariant() is ".csv" or ".xlsx" or ".tsv";

    public async Task LoadAsync(string path)
    {
        Busy = true;
        IsReading = true;
        Failed = false;
        Status = "Reading the file…";
        Columns.Clear();
        Changes.Clear();
        // Whatever was planned, and said yes to, was about the last file.
        _planVersion++;
        Plan = null;
        _reading?.Cancel();
        var reading = _reading = new CancellationTokenSource();

        try
        {
            var sheet = await Task.Run(() => ContactSheetReader.Read(path, reading.Token), reading.Token);
            _sheet = sheet;

            FileName = sheet.FileName;
            // A spreadsheet has no pages; "1 pages" was the reader's placeholder showing.
            var size = $"{Plural(sheet.Rows.Count, "row")} · {Plural(sheet.Columns.Count, "column")}";
            FileDetail = IsSpreadsheet(sheet.FileName) ? size : $"{Plural(sheet.PageCount, "page")} · {size}";
            ShapeNote = sheet.Shape switch
            {
                SheetShape.Directory =>
                    "This looks like a printed directory — a family, then everyone in it — rather than "
                    + "a table, so we read it person by person. We can only take names, email addresses "
                    + "and phone numbers from a file like this. Check the examples below; anybody with no "
                    + "way of being reached can have a number added later.",
                SheetShape.Records =>
                    "We couldn't find a row of column titles, so we guessed where each person's details "
                    + "are from their email addresses and phone numbers. We can only take names, email "
                    + "addresses and phone numbers from a file like this. Check the examples below.",
                _ => "",
            };
            HasFile = true;
            Status = "";

            var guess = ImportMapping.Guess(sheet);
            foreach (var column in guess.Columns)
                Columns.Add(new ColumnRow(
                    column.Column, column.Heading, column.Field,
                    string.Join(" · ", sheet.Sample(column.Column)),
                    Replan));

            Log.Record("import.read", Log.Details(
                ("file", Path.GetExtension(sheet.FileName)), ("pages", sheet.PageCount), ("rows", sheet.Rows.Count),
                ("columns", sheet.Columns.Count), ("headings", sheet.HeadingsFound)));

            await ReplanAsync();
        }
        catch (OperationCanceledException)
        {
            Log.Record("import.read.stopped");
            HasFile = false;
            Status = "Stopped. Nothing was read or saved — choose a file when you are ready.";
        }
        catch (ImportException e)
        {
            // Written to be shown: it says what is wrong with the file.
            Log.Failure("import.read", e, Log.Details(("path", Redact.Path(path))));
            Failed = true;
            HasFile = false;
            Status = e.Message;
        }
        catch (Exception e)
        {
            Log.Failure("import.read", e, Log.Details(("path", Redact.Path(path))));
            Failed = true;
            HasFile = false;
            Status = "That file could not be read. Check it opens on this computer, then try again — or save it as a spreadsheet (.xlsx or .csv) and import that.";
        }
        finally
        {
            Busy = false;
            IsReading = false;
        }
    }

    private static string Plural(int n, string noun) => n == 1 ? $"1 {noun}" : $"{n} {noun}s";

    /// <summary>Says how many rows carried an address or a number but no name, and
    /// decides whether that is a patchy file or a misread one.</summary>
    private void NoteTheNameless(int unnamed, int rows)
    {
        ReadLooksWrong = unnamed * 2 > rows;
        NamelessNote = unnamed == 0
            ? ""
            : ReadLooksWrong
                ? $"{unnamed} of {rows} rows have an email address or a phone number but no name we "
                  + "could find. That usually means we have read this file wrongly, not that the names "
                  + "are missing, so importing is not offered: it would quietly leave those people out. "
                  + "Choosing what each column is by hand above may fix it. If it does not, the file is "
                  + "worth reporting."
                : $"{unnamed} of {rows} rows have an email address or a phone number but no name, "
                  + "so they cannot be imported — there would be nothing to know them by and "
                  + "nothing to address a message to. Everybody else below is unaffected.";
    }

    /// <summary>Re-plans after a drop-down changes. Nothing is waiting on the answer —
    /// the screen updates when it arrives — but an exception in a task nobody awaits
    /// takes the process down, so it is caught and shown here rather than thrown into
    /// the void.</summary>
    private void Replan() => _ = ReplanSafelyAsync();

    private async Task ReplanSafelyAsync()
    {
        try
        {
            await ReplanAsync();
        }
        catch (Exception e)
        {
            // ReplanAsync catches what planning throws; this is for anything else.
            Log.Failure("import.plan", e);
            _planVersion++;
            ShowNoPlan();
            Failed = true;
            Status = CouldNotPlan;
        }
    }

    private const string CouldNotPlan =
        "That change could not be worked out. Try choosing it again; if it keeps happening, copy the log from Setup.";

    /// <summary>What the file would do, given how its columns are currently set. Run
    /// again on every change, so the numbers below the columns always belong to the
    /// choices above them — and only the newest run is allowed to say so.</summary>
    private async Task ReplanAsync()
    {
        if (_sheet is null) return;
        var version = ++_planVersion;

        // A new plan is on its way, so the old one — and any "yes" given about it — is
        // no longer what Import would do.
        Plan = null;

        var mapping = Mapping();
        MappingProblem = mapping.Problem ?? "";

        if (!mapping.IsReady || Target is null)
        {
            ShowNoPlan();
            return;
        }

        Replanning = true;
        var sheet = _sheet;
        var target = Target;
        var markMissing = MarkMissingInactive;

        // Against the list this import is aimed at, which is not necessarily the one
        // open — and on a first run is never one that exists yet.
        ImportPlan plan;
        try
        {
            await using var db = await _services.ForPlanningAsync(target.Path);
            plan = await new ImportService(db).PlanAsync(sheet, mapping, markMissing,
                areaCode: Core.Domain.PhoneNumber.AreaCode(_store.Load().DefaultAreaCode));
        }
        catch (Exception e)
        {
            Log.Failure("import.plan", e);
            // A newer change has started since and owns the screen now.
            if (version != _planVersion) return;
            ShowNoPlan();
            Failed = true;
            Status = e is ListOpenException
                ? $"‘{target.Name}’ could not be opened, so nothing can be imported into it. {e.Message}"
                : CouldNotPlan;
            return;
        }

        // A newer change has started since; its answer is the one to show.
        if (version != _planVersion) return;

        Plan = new Planned(plan, mapping, target.Path);
        Replanning = false;
        Show(plan, target);
    }

    /// <summary>Nothing to import: no numbers, no questions, and nothing for the button
    /// to apply.</summary>
    private void ShowNoPlan()
    {
        Plan = null;
        Replanning = false;
        Changes.Clear();
        InFile = Added = Updated = Deactivated = Unchanged = 0;
        GroupLine = "";
        NamelessNote = "";
        AmbiguousNote = "";
        RenameNotes = [];
        ReadNotes = [];
        DeactivationQuestion = "";
        ReadLooksWrong = false;
        Status = "";
    }

    private void Show(ImportPlan plan, ListChoice target)
    {
        Changes.Clear();
        InFile = plan.TotalInFile;
        NoteTheNameless(plan.Unnamed, plan.TotalInFile + plan.Unnamed);
        Added = plan.Added.Count;
        Updated = plan.Updated.Count;
        Deactivated = plan.Deactivated.Count;
        Unchanged = plan.Unchanged;

        foreach (var p in plan.Added)
            Changes.Add(new ChangeRow("New", p.DisplayName, Describe(p)));
        foreach (var u in plan.Updated)
            Changes.Add(new ChangeRow("Updated", u.Incoming.DisplayName,
                string.Join("   ", u.Changes.Select(c => $"{c.Field}: {Blank(c.From)} → {Blank(c.To)}"))));
        foreach (var r in plan.Reactivated)
            Changes.Add(new ChangeRow("Back", r.Incoming.DisplayName,
                "Listed again — restored with everything they had"));
        foreach (var d in plan.Deactivated)
            Changes.Add(new ChangeRow("Not listed", $"{d.LastName}, {d.FirstName}",
                "Kept and marked no longer listed — nothing is deleted"));

        GroupLine = plan.Groups.Count == 0
            ? ""
            : $"{plan.Groups.Count} {(plan.Groups.Count == 1 ? "group" : "groups")} from this file: "
              + string.Join(", ", plan.Groups.Take(8))
              + (plan.Groups.Count > 8 ? $" and {plan.Groups.Count - 8} more" : "");

        AmbiguousNote = ImportNotes.Ambiguous(plan) ?? "";
        RenameNotes = ImportNotes.PossiblyRenamed(plan);
        ReadNotes = ImportNotes.Unreadable(plan);
        DeactivationQuestion = plan.WouldDeactivateMostOfTheList
            ? ImportNotes.MostOfTheListMissing(plan, target.Name)
            : "";

        // "Nothing has changed" is true of a file nobody could be found in, and it is
        // the wrong thing to say about it — next to the warning above it reads as
        // reassurance.
        Failed = false;
        Status = ReadLooksWrong
            ? "This file has not been read properly, so nothing can be imported from it."
            : Added + Updated + Deactivated + plan.Reactivated.Count == 0
                ? "Nothing in this file has changed since the last import."
                : "Nothing has been saved yet.";
    }

    private ImportMapping Mapping() =>
        new([.. Columns.Select(c => new ColumnMapping(c.Index, c.Heading, c.Choice.Field))]);

    [RelayCommand]
    private async Task ApplyAsync()
    {
        if (_sheet is null || _planned is not { } planned || Target is null || !IsReady) return;
        Busy = true;
        try
        {
            var into = Target;

            // The plan was worked out against one list; written into another, every
            // number on screen would be wrong.
            if (!ListChoice.Same(planned.TargetPath, into.Path))
            {
                Replan();
                return;
            }

            var plan = planned.Plan with { DeactivationConfirmed = planned.Confirmed };
            var backup = File.Exists(into.Path) ? AppDatabase.BackUp(into.Path, DateTimeOffset.Now) : null;

            await using (var db = await _services.DbAtAsync(into.Path))
                await new ImportService(db).ApplyAsync(_sheet, plan, planned.Mapping, AppServices.Today);

            Log.Record("import.apply", Log.Details(
                ("added", Added), ("updated", Updated), ("deactivated", Deactivated),
                ("restored", plan.Reactivated.Count)));

            var restored = plan.Reactivated.Count;
            Done = $"Imported {FileName} into {into.Name}. {Added} added, {Updated} updated, "
                 + (restored > 0 ? $"{restored} back on the list, " : "")
                 + $"{Deactivated} marked no longer listed.";
            _services.LastImport = backup is null ? null : new ImportUndo(into.Path, into.Name, backup, FileName);
            Clear();

            // Whatever it was written into is now the list in front of the user.
            _opened(into.Path, into.Name);
        }
        catch (ImportException e)
        {
            // Written to be shown, and the backup means nothing was lost.
            Log.Failure("import.apply", e);
            Failed = true;
            Status = $"Nothing was saved. {e.Message}";
        }
        catch (Exception e)
        {
            Log.Failure("import.apply", e);
            Failed = true;
            Status = "Nothing was saved — the list could not be written to. Check no other program has it open and that the drive has room, then try again.";
        }
        finally
        {
            Busy = false;
        }
    }

    /// <summary>What to tell the People screen once this has finished, since that is
    /// where the user is put back.</summary>
    public string Done { get; private set; } = "";

    [RelayCommand]
    private async Task CancelAsync()
    {
        _reading?.Cancel();
        Clear();
        Done = "";
        await _cancelled();
    }

    private void Clear()
    {
        _planVersion++;
        _sheet = null;
        Plan = null;
        HasFile = false;
        Columns.Clear();
        Changes.Clear();
        Status = "";
        MappingProblem = "";
        GroupLine = "";
        AmbiguousNote = "";
        RenameNotes = [];
        ReadNotes = [];
        DeactivationQuestion = "";
        Replanning = false;
        MarkMissingInactive = true;
        _sheet = null;
        Plan = null;
    }

    private static string Blank(string? s) => string.IsNullOrWhiteSpace(s) ? "(none)" : s;

    private static string Describe(NormalizedPerson p)
    {
        var has = new List<string>();
        if (p.Email is not null) has.Add("email");
        if (p.PhoneRaw is not null) has.Add("phone");
        if (p.Groups.Count > 0) has.Add(string.Join(", ", p.Groups));
        return has.Count == 0 ? "Added with no contact details" : "Added with " + string.Join(", ", has);
    }
}

/// <summary>One line of what an import would do.</summary>
public sealed record ChangeRow(string Kind, string Name, string Detail)
{
    public bool IsAdded => Kind == "New";
    public bool IsUpdated => Kind == "Updated";
    public bool IsGone => Kind == "Not listed";
    public bool IsBack => Kind == "Back";
}
