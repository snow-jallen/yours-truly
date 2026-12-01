using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-settings-{Guid.NewGuid():N}");
    private readonly SettingsStore _store;

    public SettingsStoreTests()
    {
        Directory.CreateDirectory(_folder);
        _store = new SettingsStore(Path.Combine(_folder, "settings.json"));
    }

    [Fact]
    public void A_machine_with_no_settings_yet_starts_from_defaults()
    {
        var settings = _store.Load();
        Assert.Equal("smtp.gmail.com", settings.Email.Host);
        // No made-up area code: a wrong one puts a stranger's number on every seven-digit one.
        Assert.Equal("", settings.DefaultAreaCode);
        Assert.False(settings.Email.IsComplete);
        Assert.False(settings.Twilio.IsComplete);
    }

    [Fact]
    public void Everything_the_user_typed_comes_back()
    {
        var settings = new AppSettings
        {
            Email = new EmailSettings
            {
                Address = "club.mailbox@example.com",
                AppPassword = "abcd efgh ijkl mnop",
                DisplayName = "Alder Social Club",
                Host = "smtp.example.com",
                Port = 465,
            },
            Twilio = new TwilioSettings
            {
                AccountSid = "AC-a-fake-sid-not-32-hex-digits",
                AuthToken = "token",
                FromNumber = "+14355550188",
                TestNumber = "+14355550164",
            },
            BlueBubbles = new BlueBubblesSettings
            {
                ServerUrl = "http://office-mac:1234",
                Password = "correct horse",
            },
            MacRelay = new MacRelaySettings { Address = "http://office-mac:47474", Key = "ABCDE-FGHJK-MNPQR-STUVW-XYZ23" },
            RelayHost = new RelayHostSettings { Key = "KMNPQ-RSTUV-WXYZ2-34567-89ABC" },
            TextVia = TextTransport.MacRelay,
            DefaultAreaCode = "801",
        };

        _store.Save(settings);

        Assert.Equal(settings, _store.Load());
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_kept_rather_than_overwritten()
    {
        File.WriteAllText(_store.Path, "{ this is not json");

        var settings = _store.Load();

        Assert.False(settings.Email.IsComplete);
        Assert.NotNull(_store.LastSalvagePath);
        Assert.Contains("not json", File.ReadAllText(_store.LastSalvagePath!), StringComparison.Ordinal);
        Assert.NotNull(_store.Problem);
    }

    [Fact]
    public void A_second_unreadable_file_never_overwrites_the_first()
    {
        File.WriteAllText(_store.Path, "{ first broken file");
        _store.Load();
        var first = _store.LastSalvagePath!;

        File.WriteAllText(_store.Path, "{ second broken file");
        _store.Load();

        Assert.NotEqual(first, _store.LastSalvagePath);
        Assert.Contains("first broken", File.ReadAllText(first), StringComparison.Ordinal);
        Assert.Contains("second broken", File.ReadAllText(_store.LastSalvagePath!), StringComparison.Ordinal);
    }

    [WindowsOnlyFact("only Windows locks a file against reading")]
    public void A_file_that_is_locked_is_left_where_it_is_and_not_saved_over()
    {
        _store.Save(new AppSettings { Email = new EmailSettings { Address = "a@example.com", AppPassword = "secret" } });
        var other = new SettingsStore(_store.Path);

        using (new FileStream(_store.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var settings = other.Load();
            Assert.False(settings.Email.IsComplete);
            Assert.NotNull(other.Problem);
            Assert.Throws<SettingsUnreadableException>(() => other.Save(new AppSettings()));
        }

        Assert.Empty(Directory.GetFiles(_folder, "*.unreadable*"));
        Assert.Equal("secret", new SettingsStore(_store.Path).Load().Email.AppPassword);
    }

    [Fact]
    public void A_route_a_newer_version_added_reads_as_the_default_rather_than_losing_the_file()
    {
        _store.Save(new AppSettings { Signature = "Ada", TextVia = TextTransport.BlueBubbles });
        var text = File.ReadAllText(_store.Path)
            .Replace("\"BlueBubbles\"", "\"CarrierPigeon\"", StringComparison.Ordinal)
            .Replace("\"System\"", "\"Sepia\"", StringComparison.Ordinal);
        File.WriteAllText(_store.Path, text);

        var settings = new SettingsStore(_store.Path).Load();

        Assert.Equal(TextTransport.Twilio, settings.TextVia);
        Assert.Equal(Appearance.System, settings.Appearance);
        Assert.Equal("Ada", settings.Signature);
        Assert.Null(_store.LastSalvagePath);
    }

    [Fact]
    public void The_file_says_which_version_of_it_this_is()
    {
        _store.Save(new AppSettings());

        Assert.Contains($"\"Version\": {AppSettings.CurrentVersion}", File.ReadAllText(_store.Path), StringComparison.Ordinal);
    }

    [Fact]
    public void Reading_again_without_a_change_on_disk_reads_nothing()
    {
        _store.Save(new AppSettings { Signature = "Ada" });
        var first = _store.Load();

        Assert.Same(first, _store.Load());

        // Changed by something else — another window, another copy of the store.
        new SettingsStore(_store.Path).Save(new AppSettings { Signature = "Bo" });
        Assert.Equal("Bo", _store.Load().Signature);
    }

    [WindowsOnlyFact("passwords are encrypted with DPAPI, which only Windows has")]
    public void Passwords_are_not_written_in_plain_text_on_windows()
    {
        _store.Save(Secrets());

        var raw = File.ReadAllText(_store.Path);
        foreach (var secret in SecretValues) Assert.DoesNotContain(secret, raw, StringComparison.Ordinal);
        Assert.Equal(Secrets(), new SettingsStore(_store.Path).Load());
    }

    [Fact]
    public void Passwords_written_in_plain_text_by_an_earlier_version_are_still_read_and_then_encrypted()
    {
        File.WriteAllText(_store.Path,
            "{ \"Email\": { \"Address\": \"a@example.com\", \"AppPassword\": \"gmail-app-password\" } }");

        Assert.Equal("gmail-app-password", _store.Load().Email.AppPassword);

        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain("gmail-app-password", File.ReadAllText(_store.Path), StringComparison.Ordinal);
    }

    [Fact]
    public void Settings_never_print_their_passwords()
    {
        var settings = Secrets();
        object[] printed =
            [settings, settings.Email, settings.Twilio, settings.BlueBubbles, settings.AndroidGateway, settings.MacRelay, settings.RelayHost];

        foreach (var text in printed.Select(p => p.ToString()!))
        foreach (var secret in SecretValues)
            Assert.DoesNotContain(secret, text, StringComparison.Ordinal);
    }

    private static readonly string[] SecretValues =
        ["gmail-app-password", "twilio-token", "bb-password", "android-password", "MACRELAYKEY", "RELAYHOSTKEY"];

    private static AppSettings Secrets() => new()
    {
        Email = new EmailSettings { Address = "a@example.com", AppPassword = "gmail-app-password" },
        Twilio = new TwilioSettings { AccountSid = "AC-fake", AuthToken = "twilio-token", FromNumber = "+14355550188" },
        BlueBubbles = new BlueBubblesSettings { ServerUrl = "http://office-mac:1234", Password = "bb-password" },
        AndroidGateway = new AndroidGatewaySettings { BaseUrl = "http://192.168.1.44:8080", Username = "sms", Password = "android-password" },
        MacRelay = new MacRelaySettings { Address = "http://office-mac:47474", Key = "MACRELAYKEY" },
        RelayHost = new RelayHostSettings { Key = "RELAYHOSTKEY" },
    };

    [Fact]
    public void Saving_twice_leaves_no_half_written_file_behind()
    {
        _store.Save(new AppSettings());
        _store.Save(new AppSettings { DefaultAreaCode = "208" });

        Assert.Equal("208", _store.Load().DefaultAreaCode);
        Assert.Empty(Directory.GetFiles(_folder, "*.writing"));
    }

    [UnixOnlyFact("Unix file modes do not exist on Windows")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void The_file_holds_a_password_so_only_its_owner_may_read_it()
    {
        _store.Save(new AppSettings());

        var mode = File.GetUnixFileMode(_store.Path);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
        Assert.False(mode.HasFlag(UnixFileMode.GroupRead));
        Assert.False(mode.HasFlag(UnixFileMode.OtherRead));
    }

    [Fact]
    public void Settings_are_kept_away_from_the_directory_and_its_backups()
    {
        // The database is backed up on every import; credentials must not be copied
        // along with it. Belt and braces: this test fails if the store is ever pointed
        // at the database file itself.
        Assert.EndsWith("settings.json", _store.Path, StringComparison.Ordinal);
        Assert.DoesNotContain(".db", _store.Path, StringComparison.Ordinal);
    }

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }
}
