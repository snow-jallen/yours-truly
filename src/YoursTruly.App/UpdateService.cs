using YoursTruly.Core.Diagnostics;
using Velopack;
using Velopack.Sources;

namespace YoursTruly.App;

public sealed record UpdateState(string Message, bool UpdateReady = false, string? Version = null);

/// <summary>What the app needs of the updater.
///
/// An interface so the start-up check can be driven from a test without reaching
/// GitHub. A test that passed because the machine happened to be offline would prove
/// nothing, and one that passed because it did reach GitHub would fail on the day a
/// release went out.</summary>
public interface IUpdates
{
    /// <summary>False for a copy run straight from a build folder, where there is no
    /// Velopack package to replace.</summary>
    bool Installed { get; }

    Task<UpdateState> CheckAsync();
    Task<UpdateState> DownloadAsync(IProgress<int>? progress = null);
    void ApplyAndRestart();
}

/// <summary>Checks GitHub for a newer version and installs it.
///
/// Only works in an app installed from a Velopack package — run from a build folder
/// there is nothing to replace, and saying so is better than failing obscurely.</summary>
public sealed class UpdateService(string repositoryUrl) : IUpdates
{
    private UpdateManager? _manager;
    private UpdateInfo? _pending;

    /// <summary>Where releases are published: the public repository's Releases page,
    /// which carries the Velopack packages this checks for.</summary>
    public const string DefaultRepository = "https://github.com/snow-jallen/yours-truly";

    /// <summary>The running version the way the releases name it — 1.0.6, not the
    /// four-part assembly form. Every use of this is read by a person; the activity
    /// log keeps the full version, because there it is a machine record.</summary>
    public static string CurrentVersion
    {
        get
        {
            var version = System.Reflection.Assembly.GetEntryAssembly()?.GetName().Version;
            return version is null ? "unknown" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    public bool Installed
    {
        get
        {
            try { return Manager.IsInstalled; }
            catch { return false; }
        }
    }

    private UpdateManager Manager =>
        _manager ??= new UpdateManager(new GithubSource(repositoryUrl, accessToken: null, prerelease: false));

    public async Task<UpdateState> CheckAsync()
    {
        if (!Installed)
            return new UpdateState(
                "Yours Truly updates itself only when it has been installed from a release. This copy was run directly, so there is nothing to update — download a release to get updates.");

        try
        {
            _pending = await Manager.CheckForUpdatesAsync();
            if (_pending is null)
            {
                Log.Record("update.check", Log.Details(("found", false), ("version", CurrentVersion)));
                return new UpdateState($"Yours Truly is up to date — version {CurrentVersion}.");
            }

            var version = _pending.TargetFullRelease.Version.ToString();
            Log.Record("update.check", Log.Details(("found", true), ("version", version)));
            return new UpdateState($"Version {version} is available.", UpdateReady: false, Version: version);
        }
        catch (Exception e)
        {
            Log.Failure("update.check", e);
            return new UpdateState(
                "Yours Truly could not reach GitHub to look for an update. Check this computer is online and try again.");
        }
    }

    public async Task<UpdateState> DownloadAsync(IProgress<int>? progress = null)
    {
        if (_pending is null) return await CheckAsync();

        try
        {
            await Manager.DownloadUpdatesAsync(_pending, p => progress?.Report(p));
            var version = _pending.TargetFullRelease.Version.ToString();
            Log.Record("update.downloaded", Log.Details(("version", version)));
            return new UpdateState(
                $"Version {version} is ready. Yours Truly will restart to finish installing it.",
                UpdateReady: true, Version: version);
        }
        catch (Exception e)
        {
            Log.Failure("update.download", e);
            return new UpdateState(
                "The update could not be downloaded. Check this computer is online and has some free disk space, then try again.");
        }
    }

    /// <summary>Asked before restarting: true while a send is under way. The caller
    /// wires it to whatever knows — the Send screen — and until it does, nothing is
    /// assumed to be running.</summary>
    public Func<bool> IsSending { get; set; } = () => false;

    /// <summary>Restarts into the new version — but not in the middle of a send.
    /// Restarting then would stop it partway, with the people not yet reached left
    /// unrecorded; each delivery already sent is written down before the next, so the
    /// history would be honest, but the send would be cut short without anybody choosing
    /// that. The list itself is on disk and settings are saved as they change, so
    /// nothing else is lost.</summary>
    /// <remarks>Does nothing while <see cref="IsSending"/> says a send is running.</remarks>
    public void ApplyAndRestart()
    {
        if (_pending is null) return;
        if (IsSending())
        {
            Log.Record("update.deferred", Log.Details(("why", "sending")));
            return;
        }

        Log.Record("update.apply", Log.Details(("version", _pending.TargetFullRelease.Version.ToString())));
        Manager.ApplyUpdatesAndRestart(_pending);
    }
}
