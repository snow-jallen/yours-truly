using YoursTruly.Core.Diagnostics;

namespace YoursTruly.App;

/// <summary>Which kind of computer this is, and the folders it reports. Real at run
/// time; made up in the tests, so the Mac and Linux answers can be checked on Windows
/// and the other way round.</summary>
public sealed record AppPlatform(
    AppPlatform.Kind Os,
    string Home,
    string RoamingAppData,
    string LocalAppData,
    Func<string, string?> Environment)
{
    public enum Kind { Windows, Mac, Linux }

    public static AppPlatform Current => new(
        OperatingSystem.IsWindows() ? Kind.Windows : OperatingSystem.IsMacOS() ? Kind.Mac : Kind.Linux,
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile),
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData),
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
        System.Environment.GetEnvironmentVariable);

    /// <summary>An environment variable, or null when it is unset or empty — which the
    /// XDG specification says to treat alike.</summary>
    public string? Variable(string name) => Environment(name) is { Length: > 0 } value ? value : null;
}

/// <summary>Where the app keeps its own things, as opposed to where the user keeps
/// theirs.
///
/// Settings and logs are the app's business: a credentials file and a diagnostic log
/// are not documents, and putting them in Documents means the user tidies them away or
/// syncs a Twilio token to a cloud drive. Lists of people are the user's business, and
/// the app has no opinion at all about where those go — it asks, on the import screen.
///
/// Settings and logs are kept apart. The log is the thing a user is asked to send to
/// whoever is helping them, and the easy way to send a folder is to zip the whole of
/// it; with the log inside the settings folder, that zip carried every password the app
/// holds.</summary>
public static class AppPaths
{
    private const string FolderName = "Yours Truly";
    private const string UnixName = "yours-truly";

    /// <summary>The per-user application-data folder, in the place each platform means
    /// by that.
    ///
    /// Not <c>SpecialFolder.ApplicationData</c> on a Mac: .NET maps that to
    /// <c>~/.config</c>, which is a Unix convention rather than a Mac one, and a Mac
    /// user's settings belong in Application Support where their backup software will
    /// find them.</summary>
    public static string Settings => SettingsFor(AppPlatform.Current);

    public static string SettingsFor(AppPlatform platform) => platform.Os switch
    {
        AppPlatform.Kind.Mac => Path.Combine(platform.Home, "Library", "Application Support", FolderName),
        AppPlatform.Kind.Windows => Path.Combine(platform.RoamingAppData, FolderName),
        _ => Path.Combine(
            platform.Variable("XDG_CONFIG_HOME") ?? Path.Combine(platform.Home, ".config"), UnixName),
    };

    public static string SettingsFile => Path.Combine(Settings, "settings.json");

    /// <summary>Where the activity log goes, which is where each platform keeps logs:
    /// the local (not roaming) application data on Windows, so a log is not copied to a
    /// file server with a roaming profile; ~/Library/Logs on a Mac, where Console finds
    /// it; and the XDG state folder on Linux, which is the one the specification sets
    /// aside for logs.</summary>
    public static string Logs => LogsFor(AppPlatform.Current);

    public static string LogsFor(AppPlatform platform) => platform.Os switch
    {
        AppPlatform.Kind.Mac => Path.Combine(platform.Home, "Library", "Logs", FolderName),
        AppPlatform.Kind.Windows => Path.Combine(platform.LocalAppData, FolderName, "logs"),
        _ => Path.Combine(
            platform.Variable("XDG_STATE_HOME") ?? Path.Combine(platform.Home, ".local", "state"),
            UnixName, "logs"),
    };

    /// <summary>Where the log used to be, inside the settings folder.</summary>
    public static string OldLogsFor(AppPlatform platform) => Path.Combine(SettingsFor(platform), "logs");

    /// <summary>Moves a log left inside the settings folder by an earlier version to
    /// where logs go now, so the settings folder ends up holding settings and nothing
    /// else. Best-effort: a log that will not move is harmless where it is.</summary>
    public static void MoveOldLogs() => MoveOldLogs(OldLogsFor(AppPlatform.Current), Logs);

    public static void MoveOldLogs(string from, string to)
    {
        try
        {
            if (!Directory.Exists(from)) return;
            OwnerOnly.Folder(to);
            foreach (var file in Directory.EnumerateFiles(from, "*.jsonl"))
            {
                var destination = Path.Combine(to, Path.GetFileName(file));
                if (!File.Exists(destination)) File.Move(file, destination);
            }
            if (!Directory.EnumerateFileSystemEntries(from).Any()) Directory.Delete(from);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Where the file picker starts when somebody makes a new list. A
    /// suggestion and nothing more — a list is the user's document, and it goes
    /// wherever they say.</summary>
    public static string SuggestedForNewLists =>
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
}
