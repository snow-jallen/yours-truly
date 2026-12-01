using System.Text.Json.Serialization;

namespace YoursTruly.Messaging.Settings;

public sealed record EmailSettings
{
    public string Address { get; init; } = "";

    /// <summary>Not the account password — the 16-character one Google issues per app.</summary>
    public string AppPassword { get; init; } = "";

    public string DisplayName { get; init; } = "";
    public string Host { get; init; } = "smtp.gmail.com";
    public int Port { get; init; } = 587;

    public bool IsComplete => Address.Length > 0 && AppPassword.Length > 0 && Host.Length > 0;

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "EmailSettings { (not shown: holds a password) }";
}

public sealed record TwilioSettings
{
    public string AccountSid { get; init; } = "";
    public string AuthToken { get; init; } = "";

    /// <summary>The Twilio number texts and calls come from, in E.164.</summary>
    public string FromNumber { get; init; } = "";

    /// <summary>Where the Test buttons send to — the user's own phone, in E.164.</summary>
    public string TestNumber { get; init; } = "";

    /// <summary>A Twilio Messaging Service with an RCS sender attached, if there is one.
    ///
    /// Sending through the service rather than the bare number is what turns a plain
    /// text into RCS — a named, verified sender with real formatting — for the people
    /// whose phones support it. Twilio falls back to SMS from the same request for
    /// everyone else, so nobody receives less than they do today. Empty means texts go
    /// out from <see cref="FromNumber"/> as ordinary SMS.</summary>
    public string MessagingServiceSid { get; init; } = "";

    public bool SendsRichText => MessagingServiceSid.Trim().Length > 0;

    public bool IsComplete =>
        AccountSid.Length > 0 && AuthToken.Length > 0
        && (FromNumber.Length > 0 || MessagingServiceSid.Length > 0);

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "TwilioSettings { (not shown: holds a password) }";
}

/// <summary>Where texts actually leave from.</summary>
[JsonConverter(typeof(TolerantEnumConverter<TextTransport>))]
public enum TextTransport
{
    /// <summary>A messaging service. Reaches everybody, costs money, and arrives from a
    /// number nobody recognises.</summary>
    Twilio = 1,

    /// <summary>The Messages app on this Mac, which sends over the user's own line —
    /// their real number, replies in their own Messages app. Meant for a team or a
    /// committee rather than a whole directory. iPhone owners with a Mac.</summary>
    MacMessages = 2,

    /// <summary>A gateway app on the user's own Android phone, which the app asks over
    /// the local network. Same idea as the Mac route and the same limits, but it works
    /// from any computer and needs no Mac.</summary>
    AndroidGateway = 3,

    /// <summary>BlueBubbles Server on a Mac — this one or one somewhere else — which
    /// drives that Mac's Messages app the way <see cref="MacMessages"/> does here. It is
    /// how an iPhone owner sends from their own number with the app running on Windows
    /// or Linux, or on a Mac that is not the one signed in to Messages.</summary>
    BlueBubbles = 4,

    /// <summary>Yours Truly on a Mac, with "Let my other computers text through this
    /// Mac" switched on, which sends through that Mac's Messages app. The same reach as
    /// <see cref="BlueBubbles"/> without another app: it can only send, never read, and
    /// answers only its own network and Tailscale.</summary>
    MacRelay = 5,
}

public static class TextTransports
{
    /// <summary>Whether texts have to be spaced out on this route.
    ///
    /// Only for the two that send from the user's own phone number. A burst of identical
    /// texts, seconds apart to the millisecond, is what carriers' spam filters look for,
    /// and what they do about it is flag or block the number — the user's real number,
    /// the one their family calls them on. The gaps are worth the wait for that.
    ///
    /// Twilio is a different thing entirely. The number is rented for the purpose,
    /// Twilio queues and paces sends itself against the carrier limits for that number,
    /// and its whole business is sending in volume. Adding gaps on top buys nothing and
    /// costs real time: 400 texts at an average 6.5 seconds apart is three quarters of
    /// an hour with the app pinned open, against a couple of minutes without.</summary>
    public static bool NeedsPacing(this TextTransport transport) =>
        transport is not TextTransport.Twilio;
}

/// <summary>Light or dark. Most people never touch this and get whatever their
/// computer is set to; it is here for the ones who want this one app different.</summary>
[JsonConverter(typeof(TolerantEnumConverter<Appearance>))]
public enum Appearance
{
    System = 0,
    Light = 1,
    Dark = 2,
}

/// <summary>How big everything on screen is drawn. For anybody who finds the ordinary
/// size hard to read — a lot of the people this is for.</summary>
[JsonConverter(typeof(TolerantEnumConverter<TextSize>))]
public enum TextSize
{
    Normal = 0,
    Larger = 1,
    Largest = 2,
}

/// <summary>The SMS Gateway app running on the user's Android phone, in local-server
/// mode — the phone answers on the home network and nothing leaves it for anyone
/// else's server, which matters when the payload is 427 people's phone numbers.</summary>
public sealed record AndroidGatewaySettings
{
    /// <summary>What the app shows as its local address, e.g. http://192.168.1.44:8080</summary>
    public string BaseUrl { get; init; } = "";

    public string Username { get; init; } = "";
    public string Password { get; init; } = "";

    public bool IsComplete => BaseUrl.Trim().Length > 0 && Username.Length > 0 && Password.Length > 0;

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "AndroidGatewaySettings { (not shown: holds a password) }";
}

/// <summary>BlueBubbles Server, running on whichever Mac is signed in to Messages with
/// the user's Apple account. Yours Truly asks it over the network, so the Mac can be at
/// the office while the app runs at home — as long as the address reaches it.</summary>
public sealed record BlueBubblesSettings
{
    /// <summary>The address BlueBubbles Server shows, e.g. http://office-mac:1234 or a
    /// Cloudflare or ngrok address.</summary>
    public string ServerUrl { get; init; } = "";

    /// <summary>The server password set in BlueBubbles Server.</summary>
    public string Password { get; init; } = "";

    public bool IsComplete => ServerUrl.Trim().Length > 0 && Password.Length > 0;

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "BlueBubblesSettings { (not shown: holds a password) }";
}

/// <summary>Where this computer finds a Mac that texts for it — what the Mac's own Setup
/// screen shows under "Let my other computers text through this Mac".</summary>
public sealed record MacRelaySettings
{
    /// <summary>e.g. http://office-mac:47474. The port may be left off.</summary>
    public string Address { get; init; } = "";

    public string Key { get; init; } = "";

    public bool IsComplete => Address.Trim().Length > 0 && Key.Trim().Length > 0;

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "MacRelaySettings { (not shown: holds a password) }";
}

/// <summary>This Mac's side of the same thing: the key it hands out. Whether it is
/// switched on is not stored here — that is whether the login item exists, which is
/// the thing that actually decides whether it runs.</summary>
public sealed record RelayHostSettings
{
    public string Key { get; init; } = "";

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "RelayHostSettings { (not shown: holds a password) }";
}

/// <summary>One list of people and where it is kept — "Soccer team", "Primary class",
/// "Neighbours". Each is its own database file, so nothing in one can leak into another
/// and an import that empties one leaves the rest alone.
///
/// Kept in the settings rather than in any of the databases, because a list cannot be
/// the thing that remembers where the other lists are.</summary>
public sealed record SavedList(string Name, string Path)
{
    /// <summary>What to call a file nobody has named: "soccer-team.db" reads as
    /// "Soccer team", which is nearly always what was meant.</summary>
    public static string NameFor(string path)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(path).Replace('-', ' ').Replace('_', ' ');
        var words = stem.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return "Untitled list";
        var joined = string.Join(' ', words);
        return char.ToUpperInvariant(joined[0]) + joined[1..];
    }
}

public sealed record AppSettings
{
    /// <summary>The shape of the file this version writes. Older files have none and
    /// read as this; a newer one is read as far as this version understands it.</summary>
    public const int CurrentVersion = 1;

    public int Version { get; init; } = CurrentVersion;

    /// <summary>Where the open list is kept. Empty means no list is open — there is no
    /// usual place, and the app never makes one up. Stored here rather than in the
    /// database for the obvious reason.</summary>
    public string DatabasePath { get; init; } = "";

    /// <summary>Every list the app knows about, in the order the switcher shows them.
    /// Opening one puts it here, so it is one click away afterwards.</summary>
    public IReadOnlyList<SavedList> Lists { get; init; } = [];

    public TextTransport TextVia { get; init; } = TextTransport.Twilio;

    /// <summary>What goes at the bottom of every message. A message from a number
    /// nobody recognises gets ignored or reported; the same message signed gets
    /// answered, so this is the difference between the app working and not.</summary>
    public string Signature { get; init; } = "";

    public EmailSettings Email { get; init; } = new();

    /// <summary>The e-mail account with a name on it: whatever the user typed, or —
    /// when they typed nothing — the name from their signature, so mail arrives under
    /// the same name as everything else.
    ///
    /// Derived here rather than stored, because a value computed on the way into the
    /// settings is a value the Setup screen sees as an unsaved change the moment the
    /// screen opens, for something nobody typed.</summary>
    public EmailSettings EmailAs =>
        Email.DisplayName.Trim().Length > 0
            ? Email
            : Email with { DisplayName = YoursTruly.Core.Domain.Signature.SenderName(Signature) };
    public AndroidGatewaySettings AndroidGateway { get; init; } = new();
    public BlueBubblesSettings BlueBubbles { get; init; } = new();
    public MacRelaySettings MacRelay { get; init; } = new();
    public RelayHostSettings RelayHost { get; init; } = new();
    public TwilioSettings Twilio { get; init; } = new();

    /// <summary>Supplied when a file prints a seven-digit number, with no way of
    /// knowing where it is. Empty until the user says: a guessed one puts the wrong
    /// area code on every such number, and a text to a wrong number reaches a stranger.</summary>
    public string DefaultAreaCode { get; init; } = "";

    public Appearance Appearance { get; init; } = Appearance.System;

    public TextSize TextSize { get; init; } = TextSize.Normal;

    /// <summary>Written out because a record compares a list by reference, and one read
    /// back off disk is never the same object as the one that was written. Without
    /// this, Setup would report unsaved changes the moment it opened, every time.</summary>
    public bool Equals(AppSettings? other) =>
        other is not null
        && Version == other.Version
        && DatabasePath == other.DatabasePath
        && Lists.SequenceEqual(other.Lists)
        && TextVia == other.TextVia
        && Signature == other.Signature
        && Email == other.Email
        && AndroidGateway == other.AndroidGateway
        && BlueBubbles == other.BlueBubbles
        && MacRelay == other.MacRelay
        && RelayHost == other.RelayHost
        && Twilio == other.Twilio
        && DefaultAreaCode == other.DefaultAreaCode
        && Appearance == other.Appearance
        && TextSize == other.TextSize;

    public override int GetHashCode() => HashCode.Combine(
        DatabasePath, Lists.Count, TextVia, Signature, Email, AndroidGateway, BlueBubbles,
        HashCode.Combine(Twilio, DefaultAreaCode, MacRelay, RelayHost, Appearance, TextSize, Version));

    /// <summary>Never the password: a record prints every property, and a settings
    /// object that ends up in a log or an error message must not take it along.</summary>
    public override string ToString() => "AppSettings { (not shown: holds a password) }";
}

/// <summary>Reads an enum by name, and reads a name it does not know — written by a
/// newer version, or typed by hand — as the first value rather than refusing the whole
/// file. Refusing would move the settings aside and start from scratch, losing every
/// password over one setting this version has never heard of.</summary>
public sealed class TolerantEnumConverter<T> : JsonConverter<T> where T : struct, Enum
{
    private static readonly T Fallback = Enum.GetValues<T>()[0];

    public override T Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case System.Text.Json.JsonTokenType.String:
                return Enum.TryParse<T>(reader.GetString(), ignoreCase: true, out var named)
                       && Enum.IsDefined(named)
                    ? named
                    : Fallback;
            case System.Text.Json.JsonTokenType.Number when reader.TryGetInt32(out var number):
                var value = (T)Enum.ToObject(typeof(T), number);
                return Enum.IsDefined(value) ? value : Fallback;
            default:
                reader.Skip();
                return Fallback;
        }
    }

    public override void Write(System.Text.Json.Utf8JsonWriter writer, T value,
        System.Text.Json.JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

public interface ISettingsStore
{
    string Path { get; }
    AppSettings Load();
    void Save(AppSettings settings);
}
