using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using YoursTruly.App.Sending;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly IFilePicker _picker;
    private readonly IClipboardWriter _clipboard;
    private readonly ISettingsStore _store;

    /// <summary>Shared with the Setup screen rather than one each: the updater holds
    /// the downloaded update in a field, so two of them would mean the rail fetches
    /// something the Setup screen's restart button knows nothing about.</summary>
    private readonly IUpdates _updates;

    private ImportViewModel _import = null!;
    private PeopleViewModel _people = null!;
    private GroupsViewModel _groups = null!;
    private SendViewModel _send = null!;
    private ChangesViewModel _changes = null!;
    private NoListViewModel _noList = null!;
    private HistoryViewModel _history = null!;
    private SetupViewModel _setup = null!;

    /// <summary>The send that is running, if any. Held here rather than by the Send
    /// screen, which is rebuilt whenever another list opens: there is one send at a time
    /// and it outlives every screen.</summary>
    public SendSession Session { get; }

    /// <summary>Drafts, one per list, kept beside the settings.</summary>
    private readonly DraftStore _drafts;

    [ObservableProperty] private object _current;
    [ObservableProperty] private string _senderLabel;

    /// <summary>Whether anything has been typed in that the imported file does not
    /// carry. The rail only offers that screen when it has something on it: a permanent
    /// entry leading to "nothing has changed" is a place you learn to stop looking.</summary>
    [ObservableProperty] private bool _hasChanges;

    // --- which list is open ----------------------------------------------------------
    [ObservableProperty] private IReadOnlyList<ListChoice> _lists = [];
    [ObservableProperty] private string _listStatus = "";

    /// <summary>Set while a switch is being applied, so choosing a list does not set
    /// the property, which switches, which sets the property again.</summary>
    private bool _switching;

    [ObservableProperty] private ListChoice? _openList;

    /// <summary>The running version where a user can always see it, so "which version
    /// are you on?" is answered by looking rather than by hunting through Setup.</summary>
    public static string WindowTitle =>
        UpdateService.CurrentVersion is "unknown"
            ? "Yours Truly"
            : $"Yours Truly (v{UpdateService.CurrentVersion})";

    /// <summary>True once a newer version is downloaded and waiting. The rail shows a
    /// restart button only then, so the rest of the time it looks exactly as it did.</summary>
    [ObservableProperty] private bool _updateReady;

    /// <summary>What the update button last had to say. Composed here rather than in
    /// the rail, because views do not compute.</summary>
    [ObservableProperty] private string _updateCaption = "";

    [ObservableProperty] private bool _updateBusy;

    [ObservableProperty] private string _updateVersion = "";

    /// <summary>One button, two jobs: look for an update, and once one is waiting,
    /// install it. Naming the version on it means nobody has to go to Setup to find out
    /// what they are about to restart into.</summary>
    public string UpdateButton =>
        UpdateReady ? $"Restart & install v{UpdateVersion}" : "Check for updates";

    partial void OnUpdateReadyChanged(bool value) => OnPropertyChanged(nameof(UpdateButton));
    partial void OnUpdateVersionChanged(string value) => OnPropertyChanged(nameof(UpdateButton));

    /// <summary>The button on the rail. Unlike the quiet check at start-up, somebody
    /// asked, so every outcome is reported — including being run from a build folder,
    /// where there is nothing to replace.</summary>
    [RelayCommand]
    private async Task UpdateAsync()
    {
        if (UpdateReady) { _updates.ApplyAndRestart(); return; }

        UpdateBusy = true;
        UpdateCaption = "Looking…";
        try
        {
            if (!_updates.Installed)
            {
                UpdateCaption = "Running from a build folder — nothing to update.";
                return;
            }

            var found = await _updates.CheckAsync();
            if (found.Version is null) { UpdateCaption = "You have the newest version."; return; }

            UpdateCaption = $"Downloading {found.Version}…";
            var ready = await _updates.DownloadAsync();
            UpdateVersion = ready.Version ?? found.Version;
            UpdateReady = ready.UpdateReady;
            UpdateCaption = ready.UpdateReady
                ? $"Version {UpdateVersion} is downloaded and waiting"
                : ready.Message;
        }
        catch (Exception failure)
        {
            Log.Failure("update.check", failure);
            UpdateCaption = "Could not check just now.";
        }
        finally { UpdateBusy = false; }
    }

    /// <summary>Looks for a newer version and fetches it in the background, leaving the
    /// user nothing to do but restart when it suits them.
    ///
    /// Silent from end to end. Nobody asked for this, so a copy run from a build
    /// folder, a machine that is offline, and a version that is already current all
    /// look the same from the rail: nothing appears. Setup's own button still reports
    /// every one of those out loud, because there the user did ask.</summary>
    public async Task CheckForUpdateAsync()
    {
        try
        {
            if (!_updates.Installed) return;

            var found = await _updates.CheckAsync();
            if (found.Version is null) return;

            var ready = await _updates.DownloadAsync();
            if (!ready.UpdateReady) return;

            UpdateVersion = ready.Version ?? found.Version;
            UpdateCaption = $"Version {UpdateVersion} is downloaded and waiting";
            UpdateReady = true;
        }
        catch (Exception failure)
        {
            Log.Failure("update.startup", failure);
        }
    }

    [RelayCommand]
    private void RestartToUpdate() => _updates.ApplyAndRestart();

    public MainWindowViewModel(
        AppServices services, IFilePicker picker, IClipboardWriter clipboard, IUpdates? updates = null,
        SendSession? session = null)
    {
        _services = services;
        _picker = picker;
        _clipboard = clipboard;
        _updates = updates ?? new UpdateService(UpdateService.DefaultRepository);
        _store = new SettingsStore(services.SettingsPath);
        _drafts = DraftStore.Beside(services.SettingsPath);

        // An update restarts the app, which would cut a send off part way.
        Session = session ?? new SendSession(services, _store);
        if (_updates is UpdateService updater) updater.IsSending = () => Session.IsSending;
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SendSession.IsSending)) OnSendingChanged();
            if (e.PropertyName is nameof(SendSession.Done) or nameof(SendSession.Total)) CloseQuestion = CloseQuestionFor();
        };

        Build();

        _senderLabel = Label(_store.Load().Signature);
        _current = _services.HasList ? _people : _noList;
        _noList.Status = _services.OpenProblem ?? "";
        RefreshLists();
    }

    /// <summary>Puts a failure nothing else caught in place of the screen, in words,
    /// rather than letting it close the window. The app-wide handler calls this; the
    /// message has already been logged.</summary>
    public void ShowFailure(string message) => Current = new ScreenFailedViewModel(message);

    /// <summary>Every screen holds a view of one list, so opening another means
    /// building them again rather than asking each to notice.</summary>
    private void Build(SetupViewModel? keepSetup = null)
    {
        _import = new ImportViewModel(_services, _picker, _store, FinishedImporting, ShowPeopleAsync);
        _people = new PeopleViewModel(_services, ShowImportAsync);
        _groups = new GroupsViewModel(_services, SendToGroupAsync);
        _send = new SendViewModel(_services, _store, session: Session, drafts: _drafts, showSent: ShowHistoryAsync);
        _changes = new ChangesViewModel(_services, _clipboard);
        _history = new HistoryViewModel(_services, _clipboard, SendToMoreAsync, TryAgainAsync);
        _noList = new NoListViewModel(
            import: ShowImportAsync,
            openExisting: OpenFromFileAsync,
            startEmpty: StartEmptyListAsync,
            openSaved: list => { OpenList = ListChoice.Of(list); return Task.CompletedTask; });
        // The Setup being replaced may still have a change waiting to be written down,
        // and what it would write is out of date now. It is told to stand down.
        var replaced = _setup;
        _setup = keepSetup ?? new SetupViewModel(
            _services, _store,
            databases: _picker as IDatabasePicker,
            databaseChanged: OnDatabaseChanged,
            clipboard: _clipboard,
            updates: _updates);
        if (replaced is not null && !ReferenceEquals(replaced, _setup)) replaced.Retire();
        _people.Sending = _setup.Sending = Session.IsSending;
    }

    private void OnDatabaseChanged()
    {
        // Keep the user on Setup, where they just pressed the button, and keep the
        // instance they are looking at so its message does not vanish.
        var setup = _setup;
        Build(keepSetup: setup);
        RefreshLists();
        Current = setup;
    }

    // --- while a send is running ------------------------------------------------------

    /// <summary>Why the list switcher and Import are not available just now.</summary>
    public const string WaitForTheSend =
        "Wait until the send has finished \u2014 or stop it on the Send screen \u2014 before opening another list or importing.";

    /// <summary>False while a send is running, so another list cannot be opened under it.</summary>
    public bool CanSwitchList => !Session.IsSending;

    /// <summary>The tooltip on the list switcher: why it is greyed out, or nothing.</summary>
    public string? SwitchListHint => Session.IsSending ? WaitForTheSend : null;

    private void OnSendingChanged()
    {
        OnPropertyChanged(nameof(CanSwitchList));
        OnPropertyChanged(nameof(SwitchListHint));
        // A send writes into the list, so the import before it can no longer be undone
        // without erasing that.
        if (Session.IsSending) _services.LastImport = null;
        _people.Sending = _setup.Sending = Session.IsSending;
        CloseQuestion = CloseQuestionFor();
        if (!Session.IsSending)
        {
            AskingToClose = false;
            if (ListStatus == WaitForTheSend) ListStatus = "";
        }
    }

    /// <summary>The rail's "Sending 112 of 427…", from any screen: back to Send.</summary>
    [RelayCommand]
    private Task ReturnToSend() => Guarded(ShowSendAsync);

    /// <summary>Set when the window was asked to close in the middle of a send, to ask
    /// in the window whether to keep sending or stop.</summary>
    [ObservableProperty] private bool _askingToClose;
    [ObservableProperty] private string _closeQuestion = "";

    /// <summary>Raised once the user has chosen to stop and close and the send has
    /// written down where it got to. The window closes on it.</summary>
    public event Action? CloseNow;

    private string CloseQuestionFor()
    {
        if (!Session.IsSending) return "";
        var left = Session.Left;
        return $"Yours Truly is still sending ({Session.Done} of {Session.Total}). "
             + (left == 1
                 ? "If you close now, the last person won\u2019t get it."
                 : $"If you close now, the other {left} won\u2019t get it.");
    }

    /// <summary>The window is closing. True means let it; false means a send is
    /// running and the question has been put on screen instead.</summary>
    public bool MayClose()
    {
        if (!Session.IsSending) return true;
        CloseQuestion = CloseQuestionFor();
        AskingToClose = true;
        Log.Record("app.close-asked", Log.Details(("done", Session.Done), ("of", Session.Total)));
        return false;
    }

    [RelayCommand]
    private void KeepSending() => AskingToClose = false;

    /// <summary>Stops the send, waits for it to write down who it did not get to — so
    /// "Send to the rest" can finish it next time — and then closes.</summary>
    [RelayCommand]
    private async Task StopAndCloseAsync()
    {
        AskingToClose = false;
        Session.Stop();
        try { await Session.Finished; }
        catch (Exception failure) { Log.Failure("app.close-stop", failure); }
        CloseNow?.Invoke();
    }

    // --- switching between lists -----------------------------------------------------

    /// <summary>The lists on the rail, and which of them is open. Re-read from the
    /// settings rather than tracked, because Setup can add one too.</summary>
    private void RefreshLists()
    {
        _switching = true;
        var settings = _store.Load();
        Lists = ListChoice.Options(settings, _services.DatabasePath);
        OpenList = ListChoice.Find(Lists, _services.DatabasePath);
        _switching = false;
    }

    partial void OnOpenListChanged(ListChoice? value)
    {
        if (_switching || value is null) return;
        if (_services.DatabasePath is { } open && ListChoice.Same(value.Path, open)) return;
        Open(value);
    }

    /// <summary>Opens another list. A file that cannot be opened leaves the one in front
    /// of the user exactly as it was, and says so — finding out afterwards would mean
    /// the app is already pointed at it.</summary>
    private void Open(ListChoice chosen) => _ = Guarded(() => OpenPathAsync(chosen.Path, chosen.Name));

    /// <summary>Opens a list and rebuilds every screen around it. Remembers it too, so
    /// it is one click away next time rather than another trip through a file picker.
    ///
    /// Not while a send is running: the screens would be rebuilt around another list
    /// while the send went on writing to this one.</summary>
    public async Task OpenPathAsync(string path, string name)
    {
        if (Session.IsSending)
        {
            ListStatus = WaitForTheSend;
            RefreshLists();
            return;
        }

        try
        {
            await _services.SwitchToAsync(path);
        }
        catch (Exception failure)
        {
            Log.Failure("list.open", failure, Log.Details(("path", Redact.Path(path))));
            ListStatus = failure is ListOpenException
                ? $"\u201c{name}\u201d could not be opened, so nothing changed. {failure.Message}"
                : $"\u201c{name}\u201d could not be opened, so nothing changed. Check the file is still there and not open in another program, then try again.";
            _noList.Status = ListStatus;
            RefreshLists();
            return;
        }

        var settings = _store.Load();
        var known = settings.Lists.Any(l => ListChoice.Same(l.Path, path))
            ? settings.Lists
            : [.. settings.Lists, new SavedList(name, path)];
        _store.Save(settings with { DatabasePath = path, Lists = known });
        Log.Record("list.open", Log.Details(("path", Redact.Path(path))));

        Build();
        RefreshLists();
        ListStatus = "";
        await ShowPeopleAsync();
    }

    /// <summary>Runs a screen change, putting a failure in place of the screen in plain
    /// words rather than letting it go unobserved — what the rail's own handler does.</summary>
    private async Task Guarded(Func<Task> open)
    {
        try
        {
            await open();
        }
        catch (Exception failure)
        {
            Log.Failure("screen.open", failure);
            Current = new ScreenFailedViewModel(ScreenFailedViewModel.Plain);
        }
    }

    /// <summary>Where the window opens. People is the right first screen: it is where
    /// importing starts, and where somebody with a list already looks first.</summary>
    public async Task OpenFirstScreenAsync()
    {
        if (!_services.HasList) { ShowNoList(); return; }

        bool anyone;
        await using (var db = _services.Db())
            anyone = await new DirectoryService(db).AnyPeopleAsync();

        if (anyone) await ShowSendAsync();
        else await ShowPeopleAsync();
    }

    /// <summary>The list screens reload each time they are opened, so a channel chosen
    /// on one of them, or an import just applied, is reflected on the others without
    /// anything having to coordinate.</summary>
    public async Task ShowPeopleAsync()
    {
        Log.Record("screen.open", Log.Details(("screen", "people")));
        RefreshSender();
        if (ShowNoList()) return;
        Current = _people;
        await _people.LoadAsync();
        await RefreshChangesAsync();
    }

    /// <summary>Puts the "no list open" screen up instead, and says so. Every screen
    /// that reads a list goes through here, so none of them needs an empty state of its
    /// own and none of them can reach a database that is not there.</summary>
    /// <summary>Counts what is waiting on the changes screen, so the rail knows whether
    /// to offer it. Cheap, indexed, and run whenever a screen opens — an edit made on
    /// People has to show up on the rail without anything having to notify anything.</summary>
    private async Task RefreshChangesAsync()
    {
        if (!_services.HasList) { HasChanges = false; return; }
        try
        {
            await using var db = _services.Db();
            HasChanges = (await new DirectoryService(db).CorrectionsAsync()).Count > 0;
        }
        catch (Exception failure)
        {
            Log.Failure("changes.count", failure);
            HasChanges = false;
        }
    }

    private bool ShowNoList()
    {
        if (_services.HasList) return false;
        _noList.Known = _store.Load().Lists;
        Current = _noList;
        return true;
    }

    /// <summary>Opens a list from a file — one made on another computer, or the one
    /// that was open before somebody moved it.</summary>
    private async Task OpenFromFileAsync()
    {
        if (_picker is not IDatabasePicker databases) return;
        if (await databases.PickExistingAsync() is not { } path) return;
        await OpenPathAsync(path, SavedList.NameFor(path));
    }

    /// <summary>Starts a list with nobody in it, for typing people in by hand.</summary>
    private async Task StartEmptyListAsync()
    {
        if (_picker is not IDatabasePicker databases) return;
        if (await databases.PickNewAsync() is not { } path) return;
        await OpenPathAsync(path, SavedList.NameFor(path));
    }

    /// <summary>Importing has a screen but no place on the rail: it is reached from the
    /// button on People, does its one job, and hands the user straight back.</summary>
    public async Task ShowImportAsync()
    {
        if (Session.IsSending)
        {
            // An import changes the people a running send is going to. It can wait.
            Log.Record("import.deferred", Log.Details(("why", "sending")));
            await ShowPeopleAsync();
            _people.EditStatus = WaitForTheSend;
            return;
        }

        Log.Record("screen.open", Log.Details(("screen", "import")));
        Current = _import;
        await _import.ChooseFileAsync();

        // Nothing chosen — they changed their mind at the file picker, so there is
        // nothing to show and nowhere to be but back on People.
        if (!_import.HasFile && !_import.Failed) await ShowPeopleAsync();
    }

    /// <summary>An import has landed. Whatever list it went into is now the open one —
    /// including when that list did not exist a minute ago — and the user is put back
    /// on People looking at the result.</summary>
    private void FinishedImporting(string path, string name) => _ = Guarded(async () =>
    {
        var said = _import.Done;
        await OpenPathAsync(path, name);
        if (said.Length > 0) _people.EditStatus = said;
    });

    public async Task ShowGroupsAsync()
    {
        Log.Record("screen.open", Log.Details(("screen", "groups")));
        RefreshSender();
        if (ShowNoList()) return;
        Current = _groups;
        await _groups.LoadAsync();
        await RefreshChangesAsync();
    }

    /// <summary>From the Groups screen: Send, showing that group with everyone ticked.</summary>
    public async Task SendToGroupAsync(Guid groupId)
    {
        // Reached from a button inside a screen rather than from the rail, so the rail's
        // guard against a screen failing to open does not cover it; this does the same.
        await Guarded(async () =>
        {
            await ShowSendAsync();
            _send.FocusGroup(groupId);
        });
    }

    /// <summary>From Sent messages: Send, with that message filled in and everyone who
    /// already has it unticked.</summary>
    public Task SendToMoreAsync(Guid batchId) => Guarded(async () =>
    {
        await ShowSendAsync();
        await _send.FollowUpAsync(batchId);
    });

    /// <summary>From Sent messages: Send, with that message filled in and only the
    /// people it was for and did not reach ticked.</summary>
    public Task TryAgainAsync(Guid batchId) => Guarded(async () =>
    {
        await ShowSendAsync();
        await _send.FollowUpAsync(batchId, retry: true);
    });

    public async Task ShowSendAsync()
    {
        Log.Record("screen.open", Log.Details(("screen", "send")));
        RefreshSender();
        if (ShowNoList()) return;
        Current = _send;
        await _send.LoadAsync();
        await RefreshChangesAsync();
    }

    public async Task ShowChangesAsync()
    {
        Log.Record("screen.open", Log.Details(("screen", "changes")));
        RefreshSender();
        if (ShowNoList()) return;
        Current = _changes;
        await _changes.LoadAsync();
        await RefreshChangesAsync();
    }

    public async Task ShowHistoryAsync()
    {
        Log.Record("screen.open", Log.Details(("screen", "history")));
        RefreshSender();
        if (ShowNoList()) return;
        Current = _history;
        await _history.LoadAsync();
        await RefreshChangesAsync();
    }

    public void ShowSetup()
    {
        Log.Record("screen.open", Log.Details(("screen", "setup")));
        Current = _setup;
    }

    /// <summary>The rail names whoever the messages come from, which is a person rather
    /// than an organisation. Re-read on every move between screens, so a signature
    /// typed into Setup shows up without anything having to notify anything.</summary>
    private void RefreshSender()
    {
        SenderLabel = Label(_store.Load().Signature);
        RefreshLists();
    }

    private static string Label(string? signature) =>
        Signature.SenderName(signature) is { Length: > 0 } name
            ? name.ToUpperInvariant()
            : "SET UP WHO THIS IS FROM";
}

/// <summary>Shown when a screen cannot be opened, in place of the screen.</summary>
public sealed class ScreenFailedViewModel(string message)
{
    /// <summary>What to say when nothing more useful is known. The exception's own words
    /// go to the log, for whoever helps; on screen they would be a library talking.</summary>
    public const string Plain =
        "Something went wrong while opening it. If it keeps happening, copy the log from Setup and send it to whoever helps you.";

    /// <summary>The same, for something nothing caught part-way through whatever the
    /// user was doing.</summary>
    public const string Unfinished =
        "Something went wrong, and what you were doing may not have finished. If it keeps happening, copy the log from Setup and send it to whoever helps you.";

    public string Message { get; } = message;
}
