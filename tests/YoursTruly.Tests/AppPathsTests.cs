using YoursTruly.App;

namespace YoursTruly.Tests;

/// <summary>Where the app keeps its own things on each kind of computer. Checked with a
/// made-up platform, so all three answers are checked wherever the suite runs.</summary>
public sealed class AppPathsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-paths-{Guid.NewGuid():N}");

    private static AppPlatform On(AppPlatform.Kind os, params (string Name, string Value)[] variables) => new(
        os,
        Home: "/home/ada",
        RoamingAppData: @"C:\Users\ada\AppData\Roaming",
        LocalAppData: @"C:\Users\ada\AppData\Local",
        Environment: name => variables.FirstOrDefault(v => v.Name == name).Value);

    [Fact]
    public void Windows_keeps_settings_roaming_and_logs_local()
    {
        var windows = On(AppPlatform.Kind.Windows);

        Assert.Equal(Path.Combine(@"C:\Users\ada\AppData\Roaming", "Yours Truly"), AppPaths.SettingsFor(windows));
        Assert.Equal(Path.Combine(@"C:\Users\ada\AppData\Local", "Yours Truly", "logs"), AppPaths.LogsFor(windows));
    }

    [Fact]
    public void A_mac_uses_application_support_and_the_logs_folder()
    {
        var mac = On(AppPlatform.Kind.Mac);

        Assert.Equal(Path.Combine("/home/ada", "Library", "Application Support", "Yours Truly"), AppPaths.SettingsFor(mac));
        Assert.Equal(Path.Combine("/home/ada", "Library", "Logs", "Yours Truly"), AppPaths.LogsFor(mac));
    }

    [Fact]
    public void Linux_follows_the_xdg_folders_and_their_defaults()
    {
        var plain = On(AppPlatform.Kind.Linux);
        Assert.Equal(Path.Combine("/home/ada", ".config", "yours-truly"), AppPaths.SettingsFor(plain));
        Assert.Equal(Path.Combine("/home/ada", ".local", "state", "yours-truly", "logs"), AppPaths.LogsFor(plain));

        var set = On(AppPlatform.Kind.Linux, ("XDG_CONFIG_HOME", "/cfg"), ("XDG_STATE_HOME", "/state"));
        Assert.Equal(Path.Combine("/cfg", "yours-truly"), AppPaths.SettingsFor(set));
        Assert.Equal(Path.Combine("/state", "yours-truly", "logs"), AppPaths.LogsFor(set));

        // Set but empty counts as unset, as the specification says.
        var empty = On(AppPlatform.Kind.Linux, ("XDG_STATE_HOME", ""));
        Assert.Equal(Path.Combine("/home/ada", ".local", "state", "yours-truly", "logs"), AppPaths.LogsFor(empty));
    }

    [Theory]
    [InlineData(AppPlatform.Kind.Windows)]
    [InlineData(AppPlatform.Kind.Mac)]
    [InlineData(AppPlatform.Kind.Linux)]
    public void The_log_is_never_inside_the_settings_folder(AppPlatform.Kind os)
    {
        // Zipping up the log folder for whoever is helping must not send them every
        // password the app holds.
        var platform = On(os);
        var settings = AppPaths.SettingsFor(platform) + Path.DirectorySeparatorChar;

        Assert.False(AppPaths.LogsFor(platform).StartsWith(settings, StringComparison.Ordinal));
    }

    [Fact]
    public void A_log_left_in_the_settings_folder_is_moved_out_of_it()
    {
        var old = Path.Combine(_folder, "settings", "logs");
        var now = Path.Combine(_folder, "logs");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "yourstruly-2026-10-01.jsonl"), "{}");

        AppPaths.MoveOldLogs(old, now);

        Assert.True(File.Exists(Path.Combine(now, "yourstruly-2026-10-01.jsonl")));
        Assert.False(Directory.Exists(old));
    }

    [UnixOnlyFact("file modes are a Unix idea; Windows uses the profile's ACLs")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_log_is_for_its_owner_only()
    {

        var log = new JsonlActivityLog(_folder);
        log.Record("test");

        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(log.TodaysFile));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
            File.GetUnixFileMode(_folder));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { }
    }
}
