using YoursTruly.App.Relay;
using YoursTruly.Core.Diagnostics;

namespace YoursTruly.App;

/// <summary>Taking Yours Truly's own things off a computer: the accounts and passwords,
/// the settings, the log and any unsent drafts — what somebody handing on or getting rid
/// of a computer would want gone.
///
/// The lists are left exactly where they are, and so are their backups. They are the
/// user's documents, kept wherever the user chose, and an app that deletes somebody's
/// directory on the way out is the one thing worse than one that leaves its passwords
/// behind.</summary>
public static class LocalData
{
    /// <summary>What was taken away, for the screen to say.</summary>
    public sealed record Removed(int Files, int Folders, bool RelayStopped);

    public static Removed RemoveAccountsAndSettings(string settingsPath, string logsFolder, IRelayAgent relay)
    {
        var files = 0;
        var folders = 0;
        var relayStopped = false;

        // On a Mac, the login item that lets other computers text through this one. It
        // reads its key from the settings, so it goes first.
        if (relay.IsSupported && relay.IsOn)
        {
            try { relay.TurnOff(); relayStopped = true; }
            catch (Exception e) { Log.Failure("data.remove.relay", e); }
        }

        var settingsFolder = Path.GetDirectoryName(Path.GetFullPath(settingsPath)) ?? ".";
        var name = Path.GetFileName(settingsPath);

        // The settings file, and any copies of it that were set aside because they could
        // not be read — those hold the same passwords.
        foreach (var file in Directory.Exists(settingsFolder)
                     ? Directory.EnumerateFiles(settingsFolder, name + "*").ToList()
                     : [])
        {
            if (TryDelete(file)) files++;
        }

        foreach (var folder in (string[])[logsFolder, Path.Combine(settingsFolder, "drafts")])
        {
            if (!Directory.Exists(folder)) continue;
            try
            {
                Directory.Delete(folder, recursive: true);
                folders++;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A log file still held open is not a reason to stop; what can go, goes.
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                    if (TryDelete(file)) files++;
            }
        }

        return new Removed(files, folders, relayStopped);
    }

    private static bool TryDelete(string file)
    {
        try
        {
            File.Delete(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
