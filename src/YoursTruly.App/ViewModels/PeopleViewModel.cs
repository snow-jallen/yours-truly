using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.EntityFrameworkCore;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Data.Entities;

namespace YoursTruly.App.ViewModels;

/// <summary>One person in the list. Holds its own commands so a row can change a
/// channel without every template reaching back up through the tree.</summary>
public sealed partial class PersonRow : ObservableObject
{
    private readonly Func<Guid, ChannelSet, Task<bool>> _choose;
    private readonly Action<PersonRow> _edit;

    public PersonRow(
        Recipient person, Func<Guid, ChannelSet, Task<bool>> choose, Action<PersonRow> edit, string groups = "")
    {
        Person = person;
        GroupLine = groups;
        _choose = choose;
        _edit = edit;
        _channels = person.PreferredChannels;
    }

    [RelayCommand] private void Edit() => _edit(this);

    public Recipient Person { get; }
    public Guid Id => Person.Id;
    public string Name => Person.SortName;
    public string Email => Person.Email ?? "—";
    public string Phone => Person.Phone is null ? "—" : Person.PhoneForDisplay;
    public string Age => Person.Age?.ToString() ?? "—";
    public string Note => Person.Notes ?? "";
    public bool HasNote => Person.HasNote;

    /// <summary>Said beside a number the file printed without its area code, since when
    /// the one from Setup is wrong the number is a stranger's.</summary>
    public string PhoneNote => Person.AssumedAreaCode is { } code ? $"area code assumed ({code})" : "";
    public bool HasPhoneNote => PhoneNote.Length > 0;

    /// <summary>Shown only when people no longer listed are being shown at all.</summary>
    public bool NotListed => !Person.IsActive;

    // What a screen reader says for each control on the row. Each names the person,
    // because "Edit, Edit, Edit" down a list of four hundred tells nobody anything.
    public string EditLabel => $"Edit {Person.FullName}";
    public string EmailLabel => $"Email {Person.FullName}";
    public string TextLabel => $"Text {Person.FullName}";
    public string CallLabel => $"Phone call {Person.FullName}";

    /// <summary>Every group this person is in, as one line under their name — the only
    /// place on the list that says so without opening the editor.</summary>
    public string GroupLine { get; }
    public bool HasGroups => GroupLine.Length > 0;

    public string Birthday => Core.Domain.Birthday.Short(Person.BirthMonth, Person.BirthDay);

    /// <summary>Every channel this person has asked for. Several may be on at once, and
    /// each one ticked is a message that will actually go out.</summary>
    [ObservableProperty] private ChannelSet _channels;

    public bool IsEmail => Channels.Has(Channel.Email);
    public bool IsText => Channels.Has(Channel.Text);
    public bool IsVoice => Channels.Has(Channel.Voice);

    partial void OnChannelsChanged(ChannelSet value)
    {
        OnPropertyChanged(nameof(IsEmail));
        OnPropertyChanged(nameof(IsText));
        OnPropertyChanged(nameof(IsVoice));
    }

    [RelayCommand] private Task ChooseEmail() => Toggle(Channel.Email);
    [RelayCommand] private Task ChooseText() => Toggle(Channel.Text);
    [RelayCommand] private Task ChooseVoice() => Toggle(Channel.Voice);

    /// <summary>Each chip is on or off on its own, so somebody can have a text and an
    /// e-mail. Clicking one already on turns it off, which is how you get back to
    /// having chosen nothing without a button for it. If it could not be kept, the chip
    /// goes back to how it was rather than showing a choice that was never saved.</summary>
    private async Task Toggle(Channel channel)
    {
        var before = Channels;
        Channels = Channels.Toggle(channel);
        if (!await _choose(Id, Channels)) Channels = before;
    }
}

/// <summary>One group in the person editor, ticked when this person is in it.</summary>
public sealed partial class GroupTick(Guid id, string name, bool isMember) : ObservableObject
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    [ObservableProperty] private bool _isMember = isMember;
}

/// <summary>Correcting what the app holds for one person. Saving does not overwrite
/// what the imported file said — it records the correction, which is what keeps it
/// through the next import and what puts it on the Changes since import list.</summary>
public sealed partial class PersonEditor : ObservableObject
{
    private readonly Func<PersonEditor, Task> _save;
    private readonly Action _close;
    private readonly Func<PersonEditor, bool, Task>? _list;
    private readonly string? _areaCode;

    /// <summary>Correcting somebody already in the directory.</summary>
    public PersonEditor(
        Recipient person, IEnumerable<GroupSummary> groups, Func<PersonEditor, Task> save, Action close,
        Func<PersonEditor, bool, Task>? list = null, string? areaCode = null)
    {
        _save = save;
        _close = close;
        _list = list;
        _areaCode = areaCode;
        Groups = [.. groups.Select(g => new GroupTick(g.Id, g.Name, person.Groups.Contains(g.Id)))];
        Id = person.Id;
        Name = person.SortName;
        AddedByHand = person.AddedByHand;
        IsListed = person.IsActive;
        PhoneNote = person.AssumedAreaCode is { } code ? $"Area code assumed ({code}) — check it is theirs." : "";
        _lastName = person.LastName;
        _firstName = person.FirstName;
        _email = person.Email ?? "";
        _phone = person.PhoneForDisplay;
        _notes = person.Notes ?? "";
        OriginalEmail = _email;
        OriginalPhone = _phone;
        OriginalLastName = person.LastName;
        OriginalFirstName = person.FirstName;
    }

    /// <summary>Adding somebody no file carries.</summary>
    public PersonEditor(IEnumerable<GroupSummary> groups, Func<PersonEditor, Task> save, Action close,
        string? areaCode = null)
    {
        _save = save;
        _close = close;
        _areaCode = areaCode;
        Groups = [.. groups.Select(g => new GroupTick(g.Id, g.Name, false))];
        IsNew = true;
        IsListed = true;
        Name = "Someone new";
    }

    public Guid Id { get; }
    public string Name { get; }
    public bool IsNew { get; }

    /// <summary>Somebody typed in here rather than read from a file. Only they can be
    /// renamed or taken off the list here.</summary>
    public bool AddedByHand { get; }
    public bool IsListed { get; }

    /// <summary>Names can be typed for somebody new or somebody added by hand. An
    /// imported name is how the next import recognises the same person, so it is
    /// shown rather than offered for editing.</summary>
    public bool CanRename => IsNew || AddedByHand;
    public bool ShowsFixedName => !CanRename;
    public bool CanTakeOff => !IsNew && AddedByHand && IsListed;
    public bool CanPutBack => !IsNew && AddedByHand && !IsListed;
    public bool ImportedAndNotListed => !IsNew && !AddedByHand && !IsListed;

    public string Heading => IsNew ? "Add someone" : $"Edit {Name}";

    public string OriginalEmail { get; } = "";
    public string OriginalPhone { get; } = "";
    public string OriginalLastName { get; } = "";
    public string OriginalFirstName { get; } = "";

    public bool EmailCleared => OriginalEmail.Length > 0 && Email.Trim().Length == 0;
    public bool PhoneCleared => OriginalPhone.Length > 0 && Phone.Trim().Length == 0;
    public bool Renamed => !IsNew && CanRename
        && (LastName.Trim() != OriginalLastName || FirstName.Trim() != OriginalFirstName);

    public string PhoneNote { get; } = "";
    public bool HasPhoneNote => PhoneNote.Length > 0;

    public IReadOnlyList<GroupTick> Groups { get; }
    public bool HasGroups => Groups.Count > 0;

    /// <summary>Optional: a group to start with this person in it.</summary>
    [ObservableProperty] private string _newGroup = "";

    public IReadOnlySet<Guid> TickedGroups => Groups.Where(g => g.IsMember).Select(g => g.Id).ToHashSet();

    [ObservableProperty] private string _lastName = "";
    [ObservableProperty] private string _firstName = "";
    [ObservableProperty] private string _email = "";
    [ObservableProperty] private string _phone = "";
    [ObservableProperty] private string _notes = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _busy;

    /// <summary>What has been sent to this person, newest first, a line each.</summary>
    [ObservableProperty] private IReadOnlyList<string> _sent = [];
    public bool HasSent => Sent.Count > 0;
    public bool NothingSent => !IsNew && Sent.Count == 0;
    partial void OnSentChanged(IReadOnlyList<string> value)
    {
        OnPropertyChanged(nameof(HasSent));
        OnPropertyChanged(nameof(NothingSent));
    }

    public string EmailProblem => ContactCheck.Email(Email) ?? "";
    public string PhoneProblem => ContactCheck.Phone(Phone, _areaCode) ?? "";
    public bool HasEmailProblem => EmailProblem.Length > 0;
    public bool HasPhoneProblem => PhoneProblem.Length > 0;

    partial void OnEmailChanged(string value)
    {
        OnPropertyChanged(nameof(EmailProblem));
        OnPropertyChanged(nameof(HasEmailProblem));
    }

    partial void OnPhoneChanged(string value)
    {
        OnPropertyChanged(nameof(PhoneProblem));
        OnPropertyChanged(nameof(HasPhoneProblem));
    }

    [RelayCommand]
    private async Task Save()
    {
        if (CanRename && LastName.Trim().Length == 0)
        {
            Status = "A surname is needed, so there is something to sort them by.";
            return;
        }
        if (HasEmailProblem || HasPhoneProblem)
        {
            Status = "Not saved yet — fix what is marked above first.";
            return;
        }

        Busy = true;
        try { await _save(this); }
        catch (Exception e)
        {
            Log.Failure("person.save", e);
            Status = "Not saved. Something went wrong writing to the list — try again, and if it keeps happening, copy the log from Setup and send it to whoever helps you.";
        }
        finally { Busy = false; }
    }

    [RelayCommand] private void Cancel() => _close();

    [RelayCommand] private Task TakeOff() => ChangeListing(false);
    [RelayCommand] private Task PutBack() => ChangeListing(true);

    private async Task ChangeListing(bool listed)
    {
        if (_list is null) return;
        Busy = true;
        try { await _list(this, listed); }
        catch (Exception e)
        {
            Log.Failure("person.listed", e);
            Status = "That could not be changed. Try again, and if it keeps happening, copy the log from Setup.";
        }
        finally { Busy = false; }
    }
}

public sealed partial class PeopleViewModel(AppServices services, Func<Task>? importFile = null)
    : ObservableObject
{
    private AppServices Services => services;
    private IReadOnlyList<Recipient> _all = [];
    private IReadOnlyList<GroupSummary> _groups = [];
    private AudienceSort _sort = AudienceSort.ByName;

    [ObservableProperty] private IReadOnlyList<GroupChoice> _groupOptions = [GroupChoice.Any];
    [ObservableProperty] private GroupChoice? _group = GroupChoice.Any;

    [ObservableProperty] private string _search = "";
    [ObservableProperty] private string _summary = "";
    [ObservableProperty] private bool _loaded;
    [ObservableProperty] private PersonEditor? _editing;
    [ObservableProperty] private string _editStatus = "";
    [ObservableProperty] private string _problem = "";

    /// <summary>People who have dropped out of the file, or been taken off by hand, are
    /// hidden unless this is ticked. Ticking it is how somebody taken off by mistake is
    /// found and put back.</summary>
    [ObservableProperty] private bool _showNotListed;

    /// <summary>Said under the list when people are hidden by <see cref="ShowNotListed"/>.</summary>
    [ObservableProperty] private string _hiddenNote = "";

    /// <summary>Whether anybody on the list has an age or a birthday at all. A file
    /// without them would otherwise give two columns of dashes the width of the
    /// screen, and at the smallest window size squeeze the headings into each other.</summary>
    [ObservableProperty] private bool _hasAges;
    [ObservableProperty] private bool _hasBirthdays;

    public SortHeaders Headers { get; } = new();

    public bool IsEditing => Editing is not null;
    public bool HasProblem => Problem.Length > 0;

    partial void OnEditingChanged(PersonEditor? value) => OnPropertyChanged(nameof(IsEditing));
    partial void OnProblemChanged(string value) => OnPropertyChanged(nameof(HasProblem));

    public ObservableCollection<PersonRow> Rows { get; } = [];

    /// <summary>Importing lives here rather than on the rail: it is something done to
    /// the list of people, not a place to go.</summary>
    public bool CanImport => importFile is not null;

    /// <summary>Set by the window while a send is running. Importing then waits: it
    /// opens the list it writes into, which would rebuild the screens under the send.</summary>
    [ObservableProperty] private bool _sending;

    public bool CanImportNow => !Sending;
    public string? ImportHint => Sending ? MainWindowViewModel.WaitForTheSend : null;

    partial void OnSendingChanged(bool value)
    {
        OnPropertyChanged(nameof(CanImportNow));
        OnPropertyChanged(nameof(ImportHint));
        RefreshUndoOffer();
    }

    [RelayCommand]
    private async Task ImportAsync()
    {
        if (importFile is not null && !Sending) await importFile();
    }

    public async Task LoadAsync()
    {
        await using var db = services.Db();
        _all = await new DirectoryService(db).RecipientsAsync();
        _groups = await new GroupService(db).ListAsync();
        var options = GroupChoice.Options(_groups);
        var keep = GroupChoice.Find(options, Group);
        GroupOptions = options;
        Group = keep;
        RefreshUndoOffer();
        HasAges = _all.Any(p => p.Age is not null);
        HasBirthdays = _all.Any(p => p.BirthMonth is not null && p.BirthDay is not null);
        Loaded = true;
        Refresh();
    }

    partial void OnSearchChanged(string value) => Refresh();

    partial void OnGroupChanged(GroupChoice? value) => Refresh();

    partial void OnShowNotListedChanged(bool value) => Refresh();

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
        Headers.Update(_sort);
        Refresh();
    }

    private void Refresh()
    {
        if (!Loaded) return;

        var filter = new AudienceFilter
        {
            Search = string.IsNullOrWhiteSpace(Search) ? null : Search,
            Groups = AudienceFilter.OnlyGroup(Group?.Id),
            ActiveOnly = !ShowNotListed,
        };

        var shown = Audience.Select(_all, filter, _sort);
        var names = _groups.ToDictionary(g => g.Id, g => g.Name);
        Rows.Clear();
        foreach (var person in shown)
            Rows.Add(new PersonRow(person, SaveChannelsAsync, StartEditing, GroupName.Line(person.Groups, names)));

        var active = _all.Count(p => p.IsActive);
        Summary = shown.Count == active
            ? $"{active} people"
            : $"{shown.Count} of {active} people";

        var hidden = _all.Count - active;
        HiddenNote = ShowNotListed || hidden == 0
            ? ""
            : hidden == 1
                ? "1 person no longer listed is hidden."
                : $"{hidden} people no longer listed are hidden.";
    }

    // --- taking an import back ----------------------------------------------------------

    /// <summary>"Undo this import", offered after an import into this list until it is
    /// used, another list is opened or something is sent. It restores the copy taken
    /// just before. Never while a send runs: the send is writing to the list.</summary>
    [ObservableProperty] private string _undoImportLine = "";
    [ObservableProperty] private bool _confirmingUndoImport;

    public bool CanUndoImport => UndoImportLine.Length > 0;

    partial void OnUndoImportLineChanged(string value) => OnPropertyChanged(nameof(CanUndoImport));

    private void RefreshUndoOffer()
    {
        UndoImportLine = !Sending
                         && services.LastImport is { } last
                         && string.Equals(last.ListPath, services.DatabasePath, StringComparison.Ordinal)
                         && File.Exists(last.BackupPath)
            ? $"Just imported {last.FileName}."
            : "";
        if (!CanUndoImport) ConfirmingUndoImport = false;
    }

    [RelayCommand] private void StartUndoImport() => ConfirmingUndoImport = true;
    [RelayCommand] private void KeepImport() => ConfirmingUndoImport = false;

    [RelayCommand]
    private async Task UndoImportAsync()
    {
        if (Sending || services.LastImport is not { } last) return;
        ConfirmingUndoImport = false;
        try
        {
            await Task.Run(() => AppDatabase.RestoreFrom(last.BackupPath, last.ListPath));
        }
        catch (RestoreRefusedException e)
        {
            // Written to be shown, and it will not stop being true.
            Log.Record("import.undo.refused");
            services.LastImport = null;
            RefreshUndoOffer();
            Problem = $"{e.Message} The import stays.";
            return;
        }
        catch (Exception e)
        {
            Log.Failure("import.undo", e);
            Problem = $"The import could not be undone, so the list is as the import left it. The copy from before it is still at {last.BackupPath}.";
            return;
        }

        Log.Record("import.undo");
        services.LastImport = null;
        await LoadAsync();
        EditStatus = $"Undone. {last.ListName} is back exactly as it was before you imported {last.FileName}.";
    }

    /// <summary>Somebody no file carries — a spouse, a visitor, anybody the list has
    /// not caught up with.</summary>
    [RelayCommand]
    private void AddPerson()
    {
        EditStatus = "";
        Editing = new PersonEditor(_groups, SaveDetailsAsync, () => Editing = null, AreaCode());
    }

    private void StartEditing(PersonRow row)
    {
        EditStatus = "";
        var editor = new PersonEditor(row.Person, _groups, SaveDetailsAsync, () => Editing = null,
            ChangeListingAsync, AreaCode());
        Editing = editor;
        _ = ShowSentAsync(editor);
    }

    /// <summary>What has gone to this person before. Filled in after the editor opens,
    /// since nobody should wait on it to start typing.</summary>
    private async Task ShowSentAsync(PersonEditor editor)
    {
        try
        {
            await using var db = services.Db();
            var sent = await new MessageLogService(db).ForPersonAsync(editor.Id);
            editor.Sent = [.. sent.Take(20).Select(SentLine)];
        }
        catch (Exception e)
        {
            // Not worth interrupting anybody over: the editor works without it.
            Log.Failure("person.sent", e);
        }
    }

    private static string SentLine(SentDelivery d)
    {
        var when = d.At is { } at ? at.ToLocalTime().ToString("d MMM yyyy") : "not sent";
        var how = d.Channel switch
        {
            Channel.Email => "Email",
            Channel.Text => "Text",
            Channel.Voice => "Phone call",
            _ => d.Channel.ToString(),
        };
        var outcome = d.Status switch
        {
            DeliveryStatus.Sent => "went",
            DeliveryStatus.Failed => "failed",
            DeliveryStatus.Skipped => "skipped",
            _ => "not finished",
        };
        return $"{when} · {how} · {outcome}";
    }

    /// <summary>The area code from Setup, for a number typed in with seven digits; null
    /// when none is set, which leaves such a number unreadable rather than guessed.</summary>
    private string? AreaCode() =>
        PhoneNumber.AreaCode(new Messaging.Settings.SettingsStore(services.SettingsPath).Load().DefaultAreaCode);

    private async Task SaveDetailsAsync(PersonEditor editor)
    {
        if (editor.IsNew)
        {
            await using (var adding = services.Db())
            await using (var transaction = await adding.Database.BeginTransactionAsync())
            {
                var id = await new DirectoryService(adding).AddPersonAsync(
                    editor.LastName, editor.FirstName,
                    editor.Email, editor.Phone, editor.Notes, AppServices.Today, AreaCode());
                await SaveGroupsAsync(adding, id, editor);
                await transaction.CommitAsync();
            }

            Log.Record("person.add", Log.Details(
                ("gaveEmail", editor.Email.Trim().Length > 0),
                ("gavePhone", editor.Phone.Trim().Length > 0)));
            EditStatus = $"Added {editor.LastName.Trim()}. They are not in any imported file, so no import will remove them.";
            Editing = null;
            await LoadAsync();
            return;
        }

        int added;
        // One transaction for the details and the groups: a save that kept the new
        // number but lost the ticked group — or the other way round — is a save
        // nobody can tell half-happened.
        await using (var db = services.Db())
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            var directory = new DirectoryService(db);
            if (editor.Renamed) await directory.RenameAsync(editor.Id, editor.LastName, editor.FirstName);
            if (editor.EmailCleared) await directory.RemoveTypedAsync(editor.Id, ContactKind.Email);
            if (editor.PhoneCleared) await directory.RemoveTypedAsync(editor.Id, ContactKind.Phone);
            added = await directory.UpdateDetailsAsync(
                editor.Id, editor.Email, editor.Phone, editor.Notes, AppServices.Today, AreaCode());
            await SaveGroupsAsync(db, editor.Id, editor);
            await transaction.CommitAsync();
        }

        Log.Record("person.edit", Log.Details(
            ("person", editor.Id), ("newDetails", added), ("renamed", editor.Renamed),
            ("clearedEmail", editor.EmailCleared), ("clearedPhone", editor.PhoneCleared)));

        Editing = null;
        await LoadAsync();

        // Emptying a box takes away what was typed here; what the file said stays,
        // because an import owns it. Say so, or the address reappearing looks like a bug.
        var now = _all.FirstOrDefault(p => p.Id == editor.Id);
        var stillFromFile = (editor.EmailCleared && now?.Email is not null)
                            || (editor.PhoneCleared && now?.Phone is not null);
        EditStatus = stillFromFile
            ? $"Saved {editor.Name}. What your file says is still used — change it in the file, and the next import will follow."
            : added switch
            {
                0 => $"Saved {editor.Name}.",
                1 => $"Saved. One detail for {editor.Name} that your file does not have — it is on Changes since import.",
                _ => $"Saved. {added} details for {editor.Name} that your file does not have — they are on Changes since import.",
            };
    }

    /// <summary>Taking somebody added by hand off the list, or putting them back. Never
    /// a deletion: they keep everything, and can be found again with "Show people no
    /// longer listed".</summary>
    private async Task ChangeListingAsync(PersonEditor editor, bool listed)
    {
        await using (var db = services.Db())
            await new DirectoryService(db).SetListedAsync(editor.Id, listed, AppServices.Today);
        Log.Record("person.listed", Log.Details(("person", editor.Id), ("listed", listed)));

        Editing = null;
        EditStatus = listed
            ? $"{editor.Name} is back on the list, with everything they had."
            : $"Took {editor.Name} off the list. Nothing is deleted — tick “Show people no longer listed” to find them and put them back.";
        await LoadAsync();
    }

    private static async Task SaveGroupsAsync(AppDbContext db, Guid personId, PersonEditor editor)
    {
        var groups = new GroupService(db);
        await groups.SetGroupsForPersonAsync(personId, editor.TickedGroups);
        if (GroupName.Clean(editor.NewGroup) is { } name)
            await groups.SaveMembersAsync(name, [personId]);

        Log.Record("person.groups", Log.Details(
            ("person", personId), ("groups", editor.TickedGroups.Count), ("newGroup", GroupName.Clean(editor.NewGroup) is not null)));
    }

    /// <summary>Saves a chip click. False when it could not be saved, so the chip goes
    /// back and the screen says why rather than showing a choice that is not kept.</summary>
    private async Task<bool> SaveChannelsAsync(Guid personId, ChannelSet channels)
    {
        Log.Record("person.channels", Log.Details(("person", personId), ("channels", channels.ToWire())));
        try
        {
            await using var db = services.Db();
            await new DirectoryService(db).SetPreferredChannelsAsync(personId, channels);
        }
        catch (Exception e)
        {
            Log.Failure("person.channels", e);
            Problem = "That choice could not be saved, so it has been put back. Try again; if it keeps happening, copy the log from Setup and send it to whoever helps you.";
            return false;
        }

        Problem = "";
        // Keep the copy in memory in step, so re-filtering does not undo the click.
        _all = [.. _all.Select(p => p.Id == personId ? p with { PreferredChannels = channels } : p)];
        return true;
    }
}
