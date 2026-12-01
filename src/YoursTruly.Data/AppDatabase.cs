using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using YoursTruly.Core.Diagnostics;

namespace YoursTruly.Data;

/// <summary>Why a file could not be opened as a list, in words the user can act on.
/// <see cref="Exception.Message"/> is a whole sentence or two and is meant to be shown
/// as it is.</summary>
public sealed class ListOpenException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A backup that will not be put back, with a message written to be shown.</summary>
public sealed class RestoreRefusedException(string message) : Exception(message);

/// <summary>What opening a list did on the way: whether it had to bring an older list
/// up to date, and if so where the copy taken first went.</summary>
public sealed record PreparedList(string Path, string? BackupBeforeUpgrade);

/// <summary>How to open a list. Deliberately says nothing about where one lives:
/// there is no default path and no default file, because the app has no business
/// deciding where somebody's list of people is kept. The import screen asks.</summary>
public static class AppDatabase
{
    /// <summary>How many timestamped backups of one list to keep. The copies taken before
    /// an upgrade are kept as well and are not counted — there is one per upgrade.</summary>
    public const int BackupsKept = 5;

    /// <summary>The connection string for a list.
    ///
    /// Built rather than interpolated, so a folder with a semicolon or an equals sign in
    /// its name opens the file it names.
    ///
    /// Not pooled. A pooled connection keeps the file open after every context using it
    /// has been disposed, which on Windows means the list the user has just switched
    /// away from cannot be moved, renamed, copied by their backup software or deleted
    /// until the app quits. A desktop app opening a local file a few times a minute
    /// gains nothing from a pool that is worth that.
    ///
    /// Not WAL either. A list can live on a network share or in a synced cloud folder,
    /// and WAL needs shared memory those cannot give; and it puts two more files beside
    /// the list that the user would have to know to copy with it.</summary>
    public static string ConnectionString(string path, bool readOnly = false) =>
        new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            // Another copy of the app, or a backup tool, holding the file briefly is
            // waited out rather than reported.
            DefaultTimeout = 30,
        }.ToString();

    public static DbContextOptions<AppDbContext> Options(string path, bool readOnly = false) =>
        new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(ConnectionString(path, readOnly))
            .Options;

    public static AppDbContext Open(string path)
    {
        var folder = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);
        return new AppDbContext(Options(path));
    }

    /// <summary>Whether there is anything at this path worth calling a list yet. A file
    /// of no bytes is what a save dialog or a crashed start leaves behind.</summary>
    public static bool HasContent(string path) =>
        File.Exists(path) && new FileInfo(path).Length > 0;

    /// <summary>Makes sure the file at this path is a list this version of the app can
    /// use, creating it if there is nothing there, and bringing it up to date if it was
    /// made by an older version. Throws <see cref="ListOpenException"/> otherwise.
    ///
    /// Three things are refused rather than "fixed", because fixing them would damage
    /// somebody's file: one made by a newer Yours Truly (this version does not know what
    /// its later changes did, and would write over them); a database belonging to some
    /// other program (adding tables to it would not make it a list); and anything that
    /// is not a database at all.
    ///
    /// An existing list is copied before it is upgraded, so a migration that turns out
    /// to be wrong can be undone by hand. The copy sits in the backups folder beside the
    /// list, named after the migration.</summary>
    public static PreparedList Prepare(string path, DateTimeOffset now)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            string? backup = null;
            using (var db = Open(path))
            {
                var pending = HasContent(path) ? CheckIsOurs(path, db) : null;
                if (pending is { Count: > 0 }) backup = BackUpBefore(path, pending[^1]);

                // Not when there is nothing to do: Migrate takes a lock by writing to
                // the file, and opening a list to look at it should leave it untouched.
                if (pending is null or { Count: > 0 }) db.Database.Migrate();
            }

            OwnerOnly.Database(path);
            return new PreparedList(path, backup);
        }
        catch (ListOpenException)
        {
            throw;
        }
        catch (Exception e)
        {
            throw new ListOpenException(Explain(e), e);
        }
    }

    /// <summary>What to tell the user about a file that would not open.</summary>
    public static string Explain(Exception error)
    {
        for (var e = error; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case ListOpenException:
                    return e.Message;
                case SqliteException sqlite:
                    return (sqlite.SqliteErrorCode & 0xFF) switch
                    {
                        26 => "It is not a Yours Truly list, or it has been damaged.",
                        11 => "The file has been damaged.",
                        5 or 6 => "Another program is using it. Close that program and try again.",
                        8 or 23 => "Yours Truly is not allowed to change it. Check that the file is not read-only.",
                        13 => "The disk it is on is full.",
                        10 or 14 =>
                            "It could not be read from the disk. If it is kept in OneDrive, iCloud Drive or " +
                            "Dropbox, check that it has finished downloading.",
                        _ => "It could not be read as a Yours Truly list.",
                    };
                case UnauthorizedAccessException:
                    return "Yours Truly is not allowed to open it. Check that the file is not read-only " +
                           "and that your account can open it.";
                case IOException:
                    return "It could not be read from the disk. If it is kept in OneDrive, iCloud Drive or " +
                           "Dropbox, check that it has finished downloading.";
            }
        }
        return "It could not be read as a Yours Truly list.";
    }

    /// <summary>The migrations a file still needs, having made sure it is one of ours
    /// and not from the future.</summary>
    private static IReadOnlyList<string> CheckIsOurs(string path, AppDbContext db)
    {
        var tables = new List<string>();
        var applied = new List<string>();
        using (var connection = new SqliteConnection(ConnectionString(path, readOnly: true)))
        {
            connection.Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText =
                    "SELECT name FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
                using var reader = command.ExecuteReader();
                while (reader.Read()) tables.Add(reader.GetString(0));
            }

            if (tables.Count == 0) return db.Database.GetMigrations().ToList();

            if (!tables.Contains("__EFMigrationsHistory"))
                throw new ListOpenException(NotOurs);

            using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT MigrationId FROM __EFMigrationsHistory;";
                using var reader = command.ExecuteReader();
                while (reader.Read()) applied.Add(reader.GetString(0));
            }
        }

        var known = db.Database.GetMigrations().ToList();
        var unknown = applied.Except(known, StringComparer.Ordinal).ToList();
        if (unknown.Count > 0)
        {
            // Some of ours and some not: a newer Yours Truly has been at it. None of ours
            // at all: another program that happens to use the same migration tool.
            throw new ListOpenException(applied.Count > unknown.Count ? TooNew : NotOurs);
        }

        return known.Except(applied, StringComparer.Ordinal).ToList();
    }

    public const string TooNew =
        "This list was made by a newer Yours Truly. Update Yours Truly, then open it again.";

    public const string NotOurs =
        "It is a database, but it belongs to another program rather than Yours Truly, so it has been left alone.";

    /// <summary>The copy taken before a list is upgraded. Never overwritten: if one is
    /// already there from an attempt that did not finish, that one is older and so is
    /// the one worth keeping.</summary>
    private static string BackUpBefore(string path, string migration)
    {
        var folder = BackupFolder(path);
        var destination = Path.Combine(
            folder, $"{Path.GetFileNameWithoutExtension(path)}.before-{migration}.db");
        if (!File.Exists(destination)) Copy(path, destination);
        return destination;
    }

    /// <summary>The "backups" folder beside a list — where the user will find it, rather
    /// than somewhere only the app knows about. Owner-only, because every file in it is
    /// a whole copy of the list.</summary>
    public static string BackupFolder(string path)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".", "backups");
        OwnerOnly.Folder(folder);
        return folder;
    }

    /// <summary>Timestamped copy of a list, taken before every import and whenever the
    /// user asks. Returns the full path of the copy, so the screen can say where it went.
    ///
    /// Only the newest <see cref="BackupsKept"/> are kept. A list imported every week
    /// would otherwise collect a copy of everyone's phone number every week, forever, in
    /// a folder that may well be synced to somebody's cloud drive.</summary>
    public static string BackUp(string path, DateTimeOffset now)
    {
        var folder = BackupFolder(path);
        var stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss");
        var name = Path.GetFileNameWithoutExtension(path);
        // Two in the same second — an import, then another straight after — must not
        // share a name: the second would delete the first, which is the one an undo of
        // the first import needs.
        var destination = Path.Combine(folder, $"{name}-{stamp}.db");
        for (var n = 2; File.Exists(destination); n++)
            destination = Path.Combine(folder, $"{name}-{stamp}-{n}.db");
        Copy(path, destination);
        Prune(folder, name);
        return destination;
    }

    /// <summary>Copies through SQLite rather than the file system, so a list that is
    /// open — or half way through a write — is copied as a consistent whole rather than
    /// as whatever bytes happened to be on disk.</summary>
    private static void Copy(string from, string to)
    {
        if (File.Exists(to)) File.Delete(to);
        using (var source = new SqliteConnection(ConnectionString(from, readOnly: true)))
        using (var target = new SqliteConnection(ConnectionString(to)))
        {
            source.Open();
            target.Open();
            source.BackupDatabase(target);
        }
        OwnerOnly.Database(to);
    }

    /// <summary>Puts a list back exactly as a backup of it was — every person, group and
    /// message — for undoing an import. Copied through SQLite, page for page, so it is
    /// the backup's contents and nothing of what was there before.
    ///
    /// Refused with <see cref="RestoreRefusedException"/> when anything has been sent
    /// from the list since the backup was taken. Each delivery is written down so that
    /// an interrupted send leaves an honest record, and the quota bar counts those
    /// records; putting back a copy from before them would quietly erase both.</summary>
    public static void RestoreFrom(string backup, string path)
    {
        using (var source = new SqliteConnection(ConnectionString(backup, readOnly: true)))
        using (var target = new SqliteConnection(ConnectionString(path)))
        {
            source.Open();
            target.Open();
            if (SentSince(source, target)) throw new RestoreRefusedException(SentSinceBackup);
            source.BackupDatabase(target);
        }
        OwnerOnly.Database(path);
    }

    public const string SentSinceBackup =
        "Messages have been sent since this import, so undoing it would erase their record.";

    /// <summary>Whether the list holds a message, or a delivery in a state, that the
    /// backup does not — a send since, or one carried on since.</summary>
    private static bool SentSince(SqliteConnection backup, SqliteConnection list)
    {
        static HashSet<string> Rows(SqliteConnection connection, string sql)
        {
            var rows = new HashSet<string>(StringComparer.Ordinal);
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            while (reader.Read()) rows.Add(reader.GetString(0));
            return rows;
        }

        const string batches = "SELECT CAST(Id AS TEXT) FROM MessageBatches;";
        const string deliveries = "SELECT CAST(Id AS TEXT) || '|' || CAST(Status AS TEXT) FROM MessageDeliveries;";
        return !Rows(list, batches).IsSubsetOf(Rows(backup, batches))
               || !Rows(list, deliveries).IsSubsetOf(Rows(backup, deliveries));
    }

    private static void Prune(string folder, string name)
    {
        var stamped = Directory.EnumerateFiles(folder, $"{name}-????????-??????*.db")
            .Select(f => (File: f, Stamp: Stamp(Path.GetFileNameWithoutExtension(f)[(name.Length + 1)..])))
            .Where(f => f.Stamp is not null)
            .OrderByDescending(f => f.Stamp!.Value.Time, StringComparer.Ordinal)
            .ThenByDescending(f => f.Stamp!.Value.Count)
            .Select(f => f.File)
            .Skip(BackupsKept);
        foreach (var old in stamped)
        {
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>"20261001-090000", or "20261001-090000-2" for the second that second.</summary>
    private static (string Time, int Count)? Stamp(string s)
    {
        if (s.Length < 15 || s[8] != '-' || !s[..15].Remove(8, 1).All(char.IsAsciiDigit)) return null;
        if (s.Length == 15) return (s, 1);
        return s[15] == '-' && int.TryParse(s[16..], System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var n)
            ? (s[..15], n)
            : null;
    }

    /// <summary>A list to plan an import against without changing anything on disk.
    ///
    /// No file there yet — the usual case for a new list — means planning against
    /// nobody, in memory, so that looking at a plan and then cancelling leaves no empty
    /// file behind. A file that is there is opened read-only, once it has been checked
    /// and, if it is an older list, brought up to date (with its copy taken first): that
    /// is the one change that cannot be avoided, since an older list cannot be read by
    /// this version, and it happens once rather than every time the plan is redone.</summary>
    public static AppDbContext ForPlanning(string path, DateTimeOffset now)
    {
        if (!HasContent(path)) return Scratch();
        Prepare(path, now);
        return OpenReadOnly(path);
    }

    /// <summary>A list that can be read and not written. For a file already prepared.</summary>
    public static AppDbContext OpenReadOnly(string path) => new(Options(path, readOnly: true));

    /// <summary>An empty list that exists only while it is being looked at. The context
    /// owns the connection, and an in-memory database lives exactly as long as its
    /// connection, so disposing the context is all the tidying up there is.</summary>
    private static AppDbContext Scratch()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection, contextOwnsConnection: true)
            .Options);
        context.Database.EnsureCreated();
        return context;
    }
}

/// <summary>Lets `dotnet ef` build the context without an application host.</summary>
public sealed class DesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args) =>
        new(AppDatabase.Options("design-time.db"));
}
