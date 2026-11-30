using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YoursTruly.Core.Diagnostics;

namespace YoursTruly.Messaging.Settings;

/// <summary>The settings file is there but cannot be read just now — another program
/// has it locked, or the disk is having trouble. Saving is refused while this is so,
/// because writing defaults over a file that could not be read would throw away the
/// passwords in it. The message can be shown as it is.</summary>
public sealed class SettingsUnreadableException(string message, Exception? inner = null) : IOException(message, inner);

/// <summary>Keeps the accounts the app sends through in a JSON file in the app's own
/// folder. Deliberately not in the database: credentials are not directory data and
/// should not ride along in its backups.
///
/// Read often — the Send screen asks on every keystroke — so what was read is kept, and
/// the file is read again only when it has changed on disk.</summary>
public sealed class SettingsStore(string path) : ISettingsStore
{
    private static readonly JsonSerializerOptions Format = new() { WriteIndented = true };

    /// <summary>Marks a value encrypted with Windows' per-user data protection.</summary>
    private const string Protected = "dpapi:";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Yours Truly settings");

    private const string CouldNotRead =
        "Yours Truly could not read its settings file just now. Another program may be using it. " +
        "Close Yours Truly, wait a moment and open it again.";

    private readonly object _gate = new();
    private (DateTime Written, long Length, AppSettings Settings)? _cache;
    private bool _unreadable;

    public string Path => path;

    /// <summary>Where the last file that could not be understood was moved, so a typo
    /// or a half-written file never silently costs someone their Twilio token. Nothing
    /// reads it back — it is there so the user can open it and copy a value out. Each
    /// one gets its own name: a second bad file must not destroy the first.</summary>
    public string? LastSalvagePath { get; private set; }

    /// <summary>What went wrong reading the settings, as a sentence for the screen, or
    /// null when nothing did.</summary>
    public string? Problem { get; private set; }

    public AppSettings Load()
    {
        lock (_gate)
        {
            var file = new FileInfo(path);
            if (!file.Exists)
            {
                _cache = null;
                _unreadable = false;
                return new AppSettings();
            }

            if (_cache is { } kept && kept.Written == file.LastWriteTimeUtc && kept.Length == file.Length)
                return kept.Settings;

            string text;
            try
            {
                text = ReadPatiently();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Not the same as a file that is wrong. Leave it exactly where it is, carry
                // on with what was last read if anything was, and refuse to save over it.
                _unreadable = true;
                Problem = CouldNotRead;
                return _cache?.Settings ?? new AppSettings();
            }

            AppSettings read;
            try
            {
                read = JsonSerializer.Deserialize<AppSettings>(text, Format) ?? new AppSettings();
            }
            catch (JsonException)
            {
                // Starting from defaults is the only way forward, but overwriting the old
                // file on the next save would destroy credentials the user may not have
                // written down anywhere else. Keep it.
                _cache = null;
                _unreadable = false;
                Salvage();
                return new AppSettings();
            }

            _unreadable = false;
            Problem = null;
            var settings = Reveal(read, out var plaintext, out var lost);
            if (lost)
                Problem = "Some passwords in the settings could not be unlocked on this computer, so they " +
                          "need typing in again in Setup.";
            _cache = (file.LastWriteTimeUtc, file.Length, settings);

            // Written before secrets were encrypted on Windows: encrypt them now rather
            // than waiting for the user to happen to press Save.
            if (plaintext && OperatingSystem.IsWindows())
            {
                try { Write(settings); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            return settings;
        }
    }

    public void Save(AppSettings settings)
    {
        lock (_gate)
        {
            if (_unreadable)
            {
                Load();
                if (_unreadable)
                    throw new SettingsUnreadableException(
                        CouldNotRead + " Nothing was saved, so the settings you had are still there.");
            }

            Write(settings);
        }
    }

    private void Write(AppSettings settings)
    {
        var folder = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) OwnerOnly.Folder(folder);

        var stored = Hide(settings with { Version = AppSettings.CurrentVersion });
        var bytes = JsonSerializer.SerializeToUtf8Bytes(stored, Format);

        // Write beside the target, make sure it is on the disk, and move it into place,
        // so neither a crash nor a power cut half way through can leave a file that
        // parses as neither the old settings nor the new. Owner-only from its first
        // byte: it holds a mail password and a Twilio token, and unlike the directory
        // those can be used to spend money.
        var temporary = path + ".writing";
        using (var stream = new FileStream(temporary, OwnerOnly.NewFile()))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
        OwnerOnly.File(path);

        var written = new FileInfo(path);
        _cache = (written.LastWriteTimeUtc, written.Length, settings with { Version = AppSettings.CurrentVersion });
        Problem = null;
    }

    /// <summary>A file another program has open for a moment — antivirus, a backup
    /// tool, a sync client — is usually free again a moment later.</summary>
    private string ReadPatiently()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(50 * attempt);
            }
        }
    }

    private void Salvage()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var target = $"{path}.unreadable-{stamp}";
        for (var n = 2; File.Exists(target); n++) target = $"{path}.unreadable-{stamp}-{n}";

        try
        {
            File.Move(path, target, overwrite: false);
            LastSalvagePath = target;
            Problem = "The settings file could not be understood, so Yours Truly has started from fresh " +
                      $"settings. The old file is kept as {System.IO.Path.GetFileName(target)} beside it, " +
                      "in case anything in it is worth copying out.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Nothing more to do; Load still returns usable defaults, and the file has
            // not been touched.
            _unreadable = true;
            Problem = CouldNotRead;
        }
    }

    // --- secrets at rest ------------------------------------------------------------

    /// <summary>The same settings with every password, token and key passed through
    /// <paramref name="change"/>.</summary>
    private static AppSettings Secrets(AppSettings s, Func<string, string> change) => s with
    {
        Email = s.Email with { AppPassword = change(s.Email.AppPassword) },
        Twilio = s.Twilio with { AuthToken = change(s.Twilio.AuthToken) },
        BlueBubbles = s.BlueBubbles with { Password = change(s.BlueBubbles.Password) },
        AndroidGateway = s.AndroidGateway with { Password = change(s.AndroidGateway.Password) },
        MacRelay = s.MacRelay with { Key = change(s.MacRelay.Key) },
        RelayHost = s.RelayHost with { Key = change(s.RelayHost.Key) },
    };

    /// <summary>On Windows, every secret encrypted for this Windows account, so that a
    /// copy of the file — a roaming profile on a file server, a backup, a folder zipped
    /// up for somebody helping — is no use to anyone else. A Mac or Linux keeps them as
    /// they are in an owner-only file: the Keychain would ask the user's permission
    /// again after every update, because each update replaces the unsigned app.</summary>
    private static AppSettings Hide(AppSettings settings)
    {
        if (!OperatingSystem.IsWindows()) return settings;
        return Secrets(settings, Encrypt);
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static string Encrypt(string value) =>
        value.Length == 0
            ? value
            : Protected + Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser));

    private static AppSettings Reveal(AppSettings settings, out bool plaintext, out bool lost)
    {
        var sawPlain = false;
        var sawLost = false;
        var revealed = Secrets(settings, value =>
        {
            if (value.Length == 0) return value;
            if (!value.StartsWith(Protected, StringComparison.Ordinal))
            {
                sawPlain = true;
                return value;
            }

            if (!OperatingSystem.IsWindows())
            {
                // Encrypted on a Windows computer and copied here: unreadable anywhere else.
                sawLost = true;
                return "";
            }

            try
            {
                return Encoding.UTF8.GetString(ProtectedData.Unprotect(
                    Convert.FromBase64String(value[Protected.Length..]), Entropy, DataProtectionScope.CurrentUser));
            }
            catch (Exception e) when (e is CryptographicException or FormatException)
            {
                // Another Windows account's, or another computer's.
                sawLost = true;
                return "";
            }
        });
        plaintext = sawPlain;
        lost = sawLost;
        return revealed;
    }
}
