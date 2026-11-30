namespace YoursTruly.Tests;

internal static class TestPaths
{
    /// <summary>The repository root, found by walking up from the test assembly.
    /// Null rather than throwing, because xunit builds skip attributes during
    /// discovery and an exception there fails the whole run.</summary>
    public static string? RepoRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")))
                dir = dir.Parent;
            return dir?.FullName;
        }
    }

    /// <summary>One of the committed sample files. They hold no real people, so unlike
    /// the exports below they are always present.
    ///
    /// Read from samples/ rather than from a copy under Fixtures, so that the files
    /// somebody is invited to try the app on are the same bytes the suite checks. A
    /// sample that stops importing fails the build.</summary>
    public static string Layout(string name) =>
        Path.Combine(RepoRoot ?? ".", "samples", name);

    /// <summary>The environment variable that turns a missing private export from a
    /// skip into a failure. For the owner to set before a release, on the machine that
    /// has the real files: without it, a file that was renamed, moved or never copied
    /// over looks exactly like a pass.</summary>
    public const string RequirePrivateFixturesVariable = "YOURSTRULY_REQUIRE_PRIVATE_FIXTURES";

    /// <summary>True when <see cref="RequirePrivateFixturesVariable"/> is set to 1.</summary>
    public static bool RequirePrivateFixtures =>
        Environment.GetEnvironmentVariable(RequirePrivateFixturesVariable) == "1";

    /// <summary>A real LCR export, if one has been placed in the gitignored folder.
    /// Null on a machine that has never seen the real directory.</summary>
    public static string? RealReport => Private("singles.pdf");

    /// <summary>A real Organizations and Callings export, if one has been placed in
    /// the gitignored folder. Null on a machine that has never seen it.</summary>
    public static string? RealCallingsReport => Private("callings.pdf");

    /// <summary>A real printed directory — households in bands down the page, no table
    /// anywhere in it — if one has been placed in the gitignored folder.</summary>
    public static string? RealDirectory => Private("directory.pdf");

    /// <summary>A real Member List export, if one has been placed in the gitignored
    /// folder. Null on a machine that has never seen it.</summary>
    public static string? RealMemberList => Private("member-list.pdf");

    /// <summary>The path to Fixtures/private/<paramref name="file"/>, or null when it
    /// is not there.
    ///
    /// When private fixtures are required, a missing one throws instead, naming the
    /// file — so the test fails saying what is missing rather than with a null
    /// reference. Never called from a skip attribute, which runs during discovery,
    /// where a throw would take down the whole run instead of one test.</summary>
    static string? Private(string file)
    {
        var path = PrivatePath(file);
        if (path is not null || !RequirePrivateFixtures) return path;
        throw new FileNotFoundException(
            $"{RequirePrivateFixturesVariable}=1, but tests/YoursTruly.Tests/Fixtures/private/{file} is not there. " +
            "Put the export there (see the README in tests/YoursTruly.Tests/Fixtures/), or unset the variable to skip these tests.",
            file);
    }

    /// <summary>Fixtures/private/<paramref name="file"/> if it exists, otherwise null.
    /// Never throws.</summary>
    internal static string? PrivatePath(string file)
    {
        if (RepoRoot is null) return null;
        var path = Path.Combine(RepoRoot, "tests", "YoursTruly.Tests", "Fixtures", "private", file);
        return File.Exists(path) ? path : null;
    }

    /// <summary>The skip reason for a test that needs Fixtures/private/<paramref name="file"/>:
    /// null when the file is there, or when private fixtures are required — then the
    /// test runs and fails on the missing file instead of skipping past it.</summary>
    internal static string? SkipUnlessPrivate(string file, string what) =>
        PrivatePath(file) is not null || RequirePrivateFixtures
            ? null
            : $"No {what} in tests/YoursTruly.Tests/Fixtures/private/{file} — see the README in tests/YoursTruly.Tests/Fixtures/. " +
              $"Set {RequirePrivateFixturesVariable}=1 to fail instead of skipping.";
}

/// <summary>Marks a test that needs a real LCR export and skips it when none is present.</summary>
public sealed class RequiresRealReportAttribute : FactAttribute
{
    public RequiresRealReportAttribute() =>
        Skip = TestPaths.SkipUnlessPrivate("singles.pdf", "LCR export");
}

/// <summary>Marks a test that needs a real Organizations and Callings export and
/// skips it when none is present.</summary>
public sealed class RequiresRealCallingsReportAttribute : FactAttribute
{
    public RequiresRealCallingsReportAttribute() =>
        Skip = TestPaths.SkipUnlessPrivate("callings.pdf", "Organizations and Callings export");
}

/// <summary>Marks a test that needs a real printed directory and skips it when none
/// is present.</summary>
public sealed class RequiresRealDirectoryAttribute : FactAttribute
{
    public RequiresRealDirectoryAttribute() =>
        Skip = TestPaths.SkipUnlessPrivate("directory.pdf", "printed directory");
}

/// <summary>Marks a test that needs a real Member List export and skips it when none
/// is present.</summary>
public sealed class RequiresRealMemberListAttribute : FactAttribute
{
    public RequiresRealMemberListAttribute() =>
        Skip = TestPaths.SkipUnlessPrivate("member-list.pdf", "Member List export");
}
