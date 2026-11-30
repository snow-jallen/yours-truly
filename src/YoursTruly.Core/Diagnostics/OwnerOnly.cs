namespace YoursTruly.Core.Diagnostics;

/// <summary>Makes a file or folder readable by the account that owns it and nobody else.
///
/// A list holds hundreds of people's phone numbers and e-mail addresses, a backup is the
/// same again, and a log is only safe to send because it is careful. Left to the default
/// umask on a Mac or Linux they are readable by every other account on the machine,
/// which on a shared family computer is not nobody.
///
/// Windows already keeps a user's profile folders to that user, and has no mode bits to
/// set, so this does nothing there. Best-effort everywhere: a file system that cannot
/// express permissions — a USB stick, a network share — is not a reason to refuse to
/// open somebody's list.</summary>
public static class OwnerOnly
{
    public const UnixFileMode FileBits = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public const UnixFileMode FolderBits =
        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;

    /// <summary>0600, if the file exists.</summary>
    public static void File(string path)
    {
        if (OperatingSystem.IsWindows() || !System.IO.File.Exists(path)) return;
        try
        {
            System.IO.File.SetUnixFileMode(path, FileBits);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
        }
    }

    /// <summary>A database and the two files SQLite keeps beside it while it is open.</summary>
    public static void Database(string path)
    {
        File(path);
        File(path + "-wal");
        File(path + "-shm");
        File(path + "-journal");
    }

    /// <summary>Creates the folder if need be, and makes it 0700.</summary>
    public static void Folder(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        try
        {
            if (!Directory.Exists(path)) Directory.CreateDirectory(path, FolderBits);
            else System.IO.File.SetUnixFileMode(path, FolderBits);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            Directory.CreateDirectory(path);
        }
    }

    /// <summary>How to create a file that is owner-only from its first byte, rather than
    /// readable by everyone for the moment between creating it and restricting it.</summary>
    public static FileStreamOptions NewFile(System.IO.FileMode mode = System.IO.FileMode.Create)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = FileBits;
        return options;
    }
}
