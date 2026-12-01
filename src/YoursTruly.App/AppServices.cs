using YoursTruly.Core.Diagnostics;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.App;

/// <summary>Everything the app needs to exist, built once at start-up. Small enough
/// that a container would be more machinery than it saves.</summary>
public sealed class AppServices
{
    /// <summary>Which list is open, or null when none is. Null is the ordinary state on
    /// a fresh install: the app has no default list and no default place to keep one,
    /// so until somebody imports a file or starts a list by hand there is nothing open
    /// and nothing has been written anywhere.</summary>
    public string? DatabasePath { get; private set; }

    public bool HasList => DatabasePath is not null;

    /// <summary>Always in the same place, whatever the lists do — it is where their
    /// locations are recorded, so it cannot live beside any of them.</summary>
    public string SettingsPath { get; }

    /// <summary>Kept in the platform's place for logs rather than beside a list, so
    /// opening a different one does not scatter the log across folders — and not beside
    /// the settings either, so zipping up the log folder for whoever is helping never
    /// sends them the passwords as well.</summary>
    public JsonlActivityLog Activity { get; }

    /// <summary>Why the list that was open last time is not open now, as a sentence for
    /// the "no list open" screen. Null when nothing went wrong — including on a fresh
    /// install, where there was never a list to open.</summary>
    public string? OpenProblem { get; private set; }

    /// <summary>What went wrong reading the settings at start-up, if anything — said at
    /// the top of Setup. Captured here because this is the first read: a damaged file is
    /// set aside by it, and every later read finds a fresh one with nothing to report.</summary>
    public string? SettingsProblem { get; private init; }

    /// <summary>The last import, while it can still be taken back: set when one lands,
    /// offered on the People screen, and cleared once it is undone, another list is
    /// opened, or a send starts — a send writes its record into the list, and undoing
    /// the import would erase it. Null after an import into a brand-new list, which had
    /// nothing to go back to.</summary>
    public ViewModels.ImportUndo? LastImport { get; set; }

    /// <summary>Where the copy of the open list went when opening it meant upgrading it
    /// from an older version of the app. Null when it did not need upgrading.</summary>
    public string? UpgradeBackup { get; private set; }

    private AppServices(string settingsPath, string logsFolder)
    {
        SettingsPath = settingsPath;
        Activity = new JsonlActivityLog(logsFolder);
    }

    /// <summary>Starts up, opening whichever list was open last if it is still there.
    ///
    /// The paths are only ever passed in by tests. A path given outright is opened and
    /// created if it does not exist — the caller is saying which list they mean. A path
    /// merely remembered in the settings is opened only if the file is still where it
    /// was: a list on a drive that is not plugged in, or one somebody moved, should
    /// leave the app open and asking rather than recreating an empty file over the
    /// place where their directory used to be.
    ///
    /// A list that is there but will not open — damaged, locked by another program,
    /// made by a newer version, not a list at all — never stops the app starting. It
    /// starts with nothing open and <see cref="OpenProblem"/> saying why, because a list
    /// that crashes the app on every launch is one the user can never get away from.</summary>
    public static AppServices Start(
        string? databasePath = null, string? settingsPath = null, string? logsFolder = null)
    {
        var settingsFile = settingsPath ?? AppPaths.SettingsFile;
        var logs = logsFolder
            ?? (settingsPath is null
                ? AppPaths.Logs
                : Path.Combine(Path.GetDirectoryName(settingsFile) ?? ".", "logs"));
        if (settingsPath is null && logsFolder is null) AppPaths.MoveOldLogs();

        var reading = new SettingsStore(settingsFile);
        var settings = reading.Load();
        var remembered = Blank(settings.DatabasePath);
        var missing = remembered is not null && !File.Exists(remembered);

        var chosen = databasePath ?? (missing ? null : remembered);

        var services = new AppServices(settingsFile, logs) { SettingsProblem = reading.Problem };
        Log.UseForApp(services.Activity);

        if (chosen is null)
        {
            Log.Record("database.none", Log.Details(
                ("remembered", remembered is not null), ("missing", missing)));
            if (missing)
                services.OpenProblem =
                    $"“{NameOf(remembered!, settings)}” is not where it was last time. It may have been " +
                    "moved or renamed, or be on a drive that is not plugged in. Open it from where it is " +
                    "now, open another list, or import a file.";
            return services;
        }

        try
        {
            services.Use(AppDatabase.Prepare(chosen, DateTimeOffset.Now));
        }
        catch (ListOpenException e)
        {
            Log.Failure("database.open", e, Log.Details(("path", Redact.Path(chosen))));
            services.OpenProblem =
                $"“{NameOf(chosen, settings)}” could not be opened. {e.Message} Open another list or import a file.";
            return services;
        }

        Log.Record("database.open", Log.Details(
            ("path", Redact.Path(chosen)),
            ("chosen", databasePath is null ? "settings" : "given"),
            ("upgraded", services.UpgradeBackup is not null)));
        return services;
    }

    private static string NameOf(string path, AppSettings settings) =>
        settings.Lists.FirstOrDefault(l => string.Equals(l.Path, path, StringComparison.Ordinal))?.Name
        ?? SavedList.NameFor(path);

    private void Use(PreparedList list)
    {
        DatabasePath = list.Path;
        UpgradeBackup = list.BackupBeforeUpgrade;
        // The import just made is opened next, and that keeps the offer; any other list
        // takes it away.
        if (LastImport is { } last && !string.Equals(last.ListPath, list.Path, StringComparison.Ordinal))
            LastImport = null;
        OpenProblem = null;
        if (list.BackupBeforeUpgrade is not null)
            Log.Record("database.upgraded", Log.Details(("backup", Redact.Path(list.BackupBeforeUpgrade))));
    }

    /// <summary>Opens a different list, making it if it is not there. Anything that
    /// cannot be opened as one is rejected before it becomes the open list, rather than
    /// after, with a <see cref="ListOpenException"/> whose message can be shown as it is.
    ///
    /// Prefer <see cref="SwitchToAsync"/> from a screen: opening an older list upgrades
    /// it, which is not something to do on the thread that draws the window.</summary>
    public void SwitchTo(string path)
    {
        Use(AppDatabase.Prepare(path, DateTimeOffset.Now));
        Log.Record("database.switch", Log.Details(("path", Redact.Path(path))));
    }

    /// <summary><see cref="SwitchTo"/>, with the checking and upgrading done off the UI
    /// thread.</summary>
    public async Task SwitchToAsync(string path)
    {
        var prepared = await Task.Run(() => AppDatabase.Prepare(path, DateTimeOffset.Now));
        Use(prepared);
        Log.Record("database.switch", Log.Details(("path", Redact.Path(path))));
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>A context per unit of work. Desktop app, one user, no sharing.</summary>
    public AppDbContext Db() => AppDatabase.Open(
        DatabasePath ?? throw new InvalidOperationException(
            "No list is open. Every screen that reads one checks HasList first."));

    /// <summary>A context on a list other than the open one, made if it is not there
    /// yet. The import screen applies an import through this, into the list it is
    /// importing into — which is not necessarily, and on a first run is never, the one
    /// already open. Prefer <see cref="DbAtAsync"/> from a screen.</summary>
    public AppDbContext DbAt(string path)
    {
        AppDatabase.Prepare(path, DateTimeOffset.Now);
        return AppDatabase.Open(path);
    }

    /// <summary><see cref="DbAt"/>, with the checking and upgrading done off the UI thread.</summary>
    public async Task<AppDbContext> DbAtAsync(string path)
    {
        await Task.Run(() => AppDatabase.Prepare(path, DateTimeOffset.Now));
        return AppDatabase.Open(path);
    }

    /// <summary>A list to work out an import plan against, without making a file that
    /// is not there or writing to one that is. See <see cref="AppDatabase.ForPlanning"/>.
    ///
    /// The plan is redone on every change of a column, so the slow part — checking an
    /// existing file and upgrading it if it is old — is done once per file and off the
    /// UI thread. After that, and for a file that is not there yet, the answer is
    /// immediate.</summary>
    public async Task<AppDbContext> ForPlanningAsync(string path)
    {
        if (!AppDatabase.HasContent(path)) return AppDatabase.ForPlanning(path, DateTimeOffset.Now);

        lock (_ready)
            if (_ready.Contains(path)) return AppDatabase.OpenReadOnly(path);

        var context = await Task.Run(() => AppDatabase.ForPlanning(path, DateTimeOffset.Now));
        lock (_ready) _ready.Add(path);
        return context;
    }

    /// <summary>Files already checked and brought up to date in this session.</summary>
    private readonly HashSet<string> _ready = new(StringComparer.Ordinal);

    /// <summary>The day the user is living in. The server never decides this and
    /// neither does UTC.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
}

/// <summary>Lets a view model ask for a file without knowing about windows.</summary>
public interface IFilePicker
{
    Task<string?> PickPdfAsync();
}

/// <summary>Choosing a directory file: an existing one, or somewhere to make a new one.</summary>
public interface IDatabasePicker
{
    /// <summary>What a new list is offered as when there is nothing better to name it
    /// after: a plain name the user would choose themselves, not a file-system one.</summary>
    const string PlainName = "My list.db";

    Task<string?> PickExistingAsync();
    Task<string?> PickNewAsync();

    /// <summary>The same, offering a name to start from — the imported file's, say, so
    /// "spring-roster.pdf" becomes "spring-roster.db" rather than "My list.db".</summary>
    Task<string?> PickNewAsync(string suggestedName) => PickNewAsync();
}

/// <summary>Same again for the clipboard, which lives on the window.</summary>
public interface IClipboardWriter
{
    Task CopyAsync(string text);
}
