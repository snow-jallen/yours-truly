using YoursTruly.App;
using YoursTruly.App.Relay;
using YoursTruly.App.ViewModels;
using YoursTruly.Data;
using YoursTruly.Messaging.Settings;

namespace YoursTruly.Tests;

/// <summary>Light, dark, or whatever the computer says; how big; and everything else on
/// Setup that is about the person rather than an account. Those are kept the moment they
/// change rather than waiting on Save, and the accounts that do wait are not lost when
/// the screen is built again.</summary>
public sealed class AppearanceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"yourstruly-looks-{Guid.NewGuid():N}");

    private string In(string name) => Path.Combine(_folder, name);

    private SetupViewModel Setup(SettingsStore store, Action<Appearance>? looks = null,
        Action<TextSize>? size = null, IRelayAgent? relay = null) =>
        new(AppServices.Start(In("contacts.db"), store.Path), store, isMac: true,
            applyAppearance: looks ?? (_ => { }), relayAgent: relay ?? new NoRelayAgent(),
            applyTextSize: size ?? (_ => { }))
        {
            AutosaveDelay = TimeSpan.Zero,
        };

    [Fact]
    public void A_fresh_install_follows_the_computer() =>
        Assert.Equal(Appearance.System, new SettingsStore(In("settings.json")).Load().Appearance);

    [Fact]
    public void Choosing_dark_applies_it_and_keeps_it_without_saving_the_accounts()
    {
        var store = new SettingsStore(In("settings.json"));
        var applied = new List<Appearance>();
        var setup = Setup(store, applied.Add);

        setup.AppPassword = "abcd efgh ijkl mnop";
        setup.LooksDark = true;

        Assert.Equal([Appearance.Dark], applied);
        Assert.Equal(Appearance.Dark, store.Load().Appearance);
        // The password was typed but not saved, and still is not: accounts wait for Save.
        Assert.Equal("", store.Load().Email.AppPassword);
        Assert.True(setup.IsDirty);
        Assert.True(setup.EmailUnsaved);
        Assert.False(setup.LooksLikeComputer);
    }

    [Fact]
    public void The_choice_is_stored_by_name()
    {
        var store = new SettingsStore(In("settings.json"));
        store.Save(new AppSettings { Appearance = Appearance.Light, TextSize = TextSize.Largest });

        var json = File.ReadAllText(store.Path);
        Assert.Contains("\"Light\"", json, StringComparison.Ordinal);
        Assert.Contains("\"Largest\"", json, StringComparison.Ordinal);
        Assert.Equal(TextSize.Largest, store.Load().TextSize);
    }

    [Fact]
    public void A_larger_text_size_is_applied_and_kept_at_once()
    {
        var store = new SettingsStore(In("settings.json"));
        var applied = new List<TextSize>();
        var setup = Setup(store, size: applied.Add);

        setup.TextLarger = true;

        Assert.Equal([TextSize.Larger], applied);
        Assert.Equal(TextSize.Larger, store.Load().TextSize);
        Assert.False(setup.IsDirty);
        Assert.True(Looks.ScaleFor(TextSize.Largest) > Looks.ScaleFor(TextSize.Larger));
        Assert.Equal(1.0, Looks.ScaleFor(TextSize.Normal));
    }

    /// <summary>Somebody who types a signature and goes to Send has not "forgotten to
    /// save": the signature is about them, nothing needs testing, so it is kept.</summary>
    [Fact]
    public void The_signature_your_mobile_and_area_code_are_kept_as_they_are_typed()
    {
        var store = new SettingsStore(In("settings.json"));
        var setup = Setup(store);

        setup.Signature = "Jonathan Allen, Thunder FC";
        setup.TestNumber = "+14355550164";
        setup.AreaCode = "435";

        var saved = store.Load();
        Assert.Equal("Jonathan Allen, Thunder FC", saved.Signature);
        Assert.Equal("+14355550164", saved.Twilio.TestNumber);
        Assert.Equal("435", saved.DefaultAreaCode);
        Assert.False(setup.IsDirty);
    }

    [Fact]
    public void An_area_code_that_is_not_one_says_so_and_is_not_kept()
    {
        var store = new SettingsStore(In("settings.json"));
        var setup = Setup(store);
        setup.AreaCode = "208";

        setup.AreaCode = "12";

        Assert.Equal("An area code is three digits, such as 435.", setup.AreaCodeProblem);
        Assert.Equal("208", store.Load().DefaultAreaCode);
        Assert.False(setup.IsDirty);
    }

    /// <summary>Opening a different list rebuilds every screen. A half-typed password
    /// used to go with it, silently.</summary>
    [Fact]
    public void Account_details_not_saved_yet_survive_the_screen_being_built_again()
    {
        var store = new SettingsStore(In("settings.json"));
        Setup(store).EmailAddress = "jonathan@example.com";

        var again = Setup(store);

        Assert.Equal("jonathan@example.com", again.EmailAddress);
        Assert.True(again.IsDirty);
        Assert.Equal("", store.Load().Email.Address);

        again.SaveCommand.Execute(null);
        Assert.Equal("jonathan@example.com", Setup(store).EmailAddress);
        Assert.False(Setup(store).IsDirty);
    }

    [Fact]
    public void A_problem_reading_the_settings_is_said_at_the_top_of_setup()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(In("settings.json"), "{ this is not json");
        var store = new SettingsStore(In("settings.json"));

        var setup = Setup(store);

        Assert.True(setup.HasSettingsProblem);
        Assert.Contains("started from fresh", setup.SettingsProblem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_backup_says_where_it_went_in_full()
    {
        var store = new SettingsStore(In("settings.json"));
        var setup = Setup(store);

        setup.BackUpNowCommand.Execute(null);

        Assert.StartsWith("Backed up to ", setup.BackupStatus, StringComparison.Ordinal);
        var path = setup.BackupStatus["Backed up to ".Length..];
        Assert.True(Path.IsPathRooted(path));
        Assert.True(File.Exists(path));
    }

    /// <summary>The accounts go; the lists, which are the user's own files, and their
    /// backups do not.</summary>
    [Fact]
    public void Removing_the_accounts_leaves_the_lists_and_their_backups()
    {
        var store = new SettingsStore(In("settings.json"));
        var relay = new PretendLoginItem();
        relay.TurnOn();
        var setup = Setup(store, relay: relay);
        setup.AppPassword = "abcd efgh ijkl mnop";
        setup.SaveCommand.Execute(null);
        var backup = AppDatabase.BackUp(In("contacts.db"), DateTimeOffset.Now);
        File.WriteAllText(In("settings.json.unreadable-20260101-000000"), "{}");
        Directory.CreateDirectory(In("logs"));
        File.WriteAllText(Path.Combine(In("logs"), "activity.jsonl"), "{}");

        setup.StartRemovingCommand.Execute(null);
        Assert.True(setup.ConfirmingRemoval);
        setup.RemoveAccountsCommand.Execute(null);

        Assert.False(File.Exists(store.Path));
        Assert.False(File.Exists(In("settings.json.unreadable-20260101-000000")));
        Assert.False(Directory.Exists(In("logs")));
        Assert.False(relay.IsOn);
        Assert.True(File.Exists(In("contacts.db")));
        Assert.True(File.Exists(backup));
        Assert.Contains("Your lists and their backups are where they were", setup.RemovalStatus, StringComparison.Ordinal);

        // And nothing typed afterwards brings the settings file back behind their back.
        setup.Signature = "Somebody";
        Assert.False(File.Exists(store.Path));
    }

    private sealed class PretendLoginItem : IRelayAgent
    {
        public bool IsSupported => true;
        public bool IsOn { get; private set; }
        public void TurnOn() => IsOn = true;
        public void TurnOff() => IsOn = false;
        public void Restart() { }
        public void EnsureRunning() { }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true); }
        catch (IOException) { /* a temp folder left behind harms nothing */ }
    }
}
