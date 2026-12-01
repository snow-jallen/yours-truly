using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace YoursTruly.Messaging.Relay;

/// <summary>What Yours Truly on one computer says to Yours Truly on a Mac when it wants a
/// text sent from the Mac's Messages app. Small on purpose: one way to check the Mac is
/// there, one way to send a text, and nothing that reads anything back. The relay can be
/// asked to send and that is all — so somebody who got hold of the key could send texts
/// as you, but could never read a word of your messages.</summary>
public static class RelayProtocol
{
    /// <summary>Picked to be out of the way of anything else likely to be running.</summary>
    public const int DefaultPort = 47474;

    public const string PingPath = "/yours-truly/ping";
    public const string TextPath = "/yours-truly/text";

    /// <summary>Longer than any text anybody means to send, short enough that a request
    /// cannot be used to fill the Mac's memory.</summary>
    public const int LongestText = 5_000;
    public const int LargestBody = 64 * 1024;
}

public sealed record RelayTextRequest(
    [property: JsonPropertyName("to")] string? To,
    [property: JsonPropertyName("text")] string? Text);

/// <summary>Every answer the relay gives. <see cref="Reason"/> is a fixed word from
/// <see cref="RelayReasons"/> that the asking computer turns into a sentence of its own:
/// nothing the Mac's Messages app said ever crosses the network.</summary>
public sealed record RelayAnswer
{
    [JsonPropertyName("sent")] public bool? Sent { get; init; }
    [JsonPropertyName("reason")] public string? Reason { get; init; }

    /// <summary>Only for copies of Yours Truly from before requests were signed, which
    /// show this as it stands. It is always one fixed sentence: see
    /// <see cref="RelayReasons.UpdateSentence"/>.</summary>
    [JsonPropertyName("error")] public string? Error { get; init; }

    [JsonPropertyName("limit")] public int? Limit { get; init; }
    [JsonPropertyName("app")] public string? App { get; init; }
    [JsonPropertyName("version")] public string? Version { get; init; }
    [JsonPropertyName("paused")] public bool? Paused { get; init; }

    /// <summary>How many more texts the Mac will send this hour and in the rolling day.</summary>
    [JsonPropertyName("hourLeft")] public int? HourLeft { get; init; }
    [JsonPropertyName("dayLeft")] public int? DayLeft { get; init; }
}

public static class RelayReasons
{
    public const string Paused = "paused";
    public const string Hour = "hour";
    public const string Day = "day";
    public const string LockedOut = "locked";
    public const string NotPrivate = "not-private";
    public const string BadRequest = "bad-request";
    public const string WrongKey = "wrong-key";

    /// <summary>The request carried the key itself, the way Yours Truly did before
    /// requests were signed. The key is never looked at: the computer asking is told to
    /// update.</summary>
    public const string Update = "update";

    /// <summary>Signed properly, but its time is too far from the Mac's.</summary>
    public const string Clock = "clock";

    /// <summary>Signed properly, but a request with the same one-time number has been
    /// seen already — a copy of an earlier request played back.</summary>
    public const string Replay = "replay";

    /// <summary>Signed properly, but before the relay last started. The one-time numbers
    /// it had seen were forgotten when it stopped, so it cannot tell such a request from
    /// a copy played back, and sends nothing.</summary>
    public const string BeforeStart = "before-start";

    /// <summary>Too many requests at once, or one waited too long behind the others.</summary>
    public const string Busy = "busy";

    /// <summary>What computers from before signing show, since they show the error
    /// sentence as it stands.</summary>
    public const string UpdateSentence =
        "Update Yours Truly on this computer to keep texting through the Mac.";
}

/// <summary>How a request proves it holds the key without sending it, and how an answer
/// proves it came from the Mac that holds it.
///
/// Each request carries the time, a random one-time number, and an HMAC-SHA256 over the
/// method, path, time, number and a hash of the body, keyed with the relay key. The Mac
/// refuses a time more than <see cref="Skew"/> from its own and any one-time number it
/// has already seen, so a request copied off the network cannot be sent again. Each
/// answer is signed the same way over its status, its time, the request's one-time
/// number and a hash of its body, so something pretending to be the Mac can neither
/// learn the key nor say a text went when it did not.</summary>
public static class RelaySignature
{
    public const string TimeHeader = "X-Yours-Truly-Time";
    public const string NonceHeader = "X-Yours-Truly-Nonce";
    public const string SignatureHeader = "X-Yours-Truly-Signature";

    /// <summary>How far apart the two computers' clocks may be. Generous, because both
    /// usually set themselves from the internet but a laptop just out of sleep may not
    /// have yet.</summary>
    public static readonly TimeSpan Skew = TimeSpan.FromSeconds(90);

    public static string NewNonce() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();

    /// <summary>Hex digits only, and long enough to be random: anything else is not one
    /// of ours.</summary>
    public static bool IsNonce(string? nonce) =>
        nonce is { Length: >= 16 and <= 64 } && nonce.All(char.IsAsciiHexDigit);

    public static bool TryReadTime(string? header, out long seconds) =>
        long.TryParse(header, NumberStyles.None, CultureInfo.InvariantCulture, out seconds);

    public static string ForRequest(
        string key, string method, string path, long time, string nonce, ReadOnlySpan<byte> body) =>
        Sign(key, $"yours-truly request\n{method.ToUpperInvariant()}\n{path}\n{time.ToString(CultureInfo.InvariantCulture)}\n{nonce}\n{Hash(body)}");

    public static string ForAnswer(string key, int status, long time, string nonce, ReadOnlySpan<byte> body) =>
        Sign(key, $"yours-truly answer\n{status.ToString(CultureInfo.InvariantCulture)}\n{time.ToString(CultureInfo.InvariantCulture)}\n{nonce}\n{Hash(body)}");

    /// <summary>Compared in constant time, so how long a refusal takes says nothing
    /// about how much of a guess was right.</summary>
    public static bool Same(string? offered, string expected)
    {
        if (offered is null) return false;
        var a = Encoding.ASCII.GetBytes(offered.Trim().ToLowerInvariant());
        var b = Encoding.ASCII.GetBytes(expected);
        return CryptographicOperations.FixedTimeEquals(a, b);
    }

    private static string Sign(string key, string text) =>
        Convert.ToHexString(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(RelayKey.Normalise(key)), Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string Hash(ReadOnlySpan<byte> body) =>
        Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();
}

/// <summary>The key a Mac hands out to the computers allowed to send through it.
///
/// Twenty-five characters in five groups, from an alphabet with no 0/O or 1/I/L to
/// confuse, so it survives being read out over the phone as well as pasted. That is
/// 125 random bits, which is far beyond guessing — and the relay locks a computer out
/// after a handful of wrong ones anyway. It never crosses the network: requests are
/// signed with it instead (<see cref="RelaySignature"/>).</summary>
public static class RelayKey
{
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string New()
    {
        Span<char> chars = stackalloc char[25];
        for (var i = 0; i < chars.Length; i++)
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        var raw = new string(chars);
        return string.Join('-', Enumerable.Range(0, 5).Select(g => raw.Substring(g * 5, 5)));
    }

    /// <summary>Upper case, with the dashes and spaces gone, so a key typed in lower case
    /// or pasted with a space on the end still matches.</summary>
    public static string Normalise(string? key) =>
        new((key ?? "").Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    /// <summary>Compared in constant time, so how long a refusal takes says nothing
    /// about how much of a guess was right.</summary>
    public static bool Matches(string? offered, string? expected)
    {
        var a = Normalise(offered);
        var b = Normalise(expected);
        if (b.Length == 0) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));
    }
}

/// <summary>Who the relay is willing to talk to at all: this Mac itself, the private
/// network it is on, and a Tailscale network. Never the open internet — even if somebody
/// forwarded the port on their router by mistake, a request from outside is refused
/// before the key is even looked at.</summary>
public static class NetworkScope
{
    /// <summary>Loopback, the private IPv4 ranges, link-local, and IPv6 unique-local
    /// (which includes Tailscale's own fd7a:115c:a1e0::/48). Not 100.64.0.0/10: that is
    /// Tailscale's range but also every carrier's shared address space, so it counts
    /// only when it is Tailscale — see <see cref="IsNearby"/>.</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return true;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] == 10                                  // 10.0.0.0/8
                || (b[0] == 172 && b[1] is >= 16 and <= 31)    // 172.16.0.0/12
                || (b[0] == 192 && b[1] == 168)                // 192.168.0.0/16
                || (b[0] == 169 && b[1] == 254);               // link-local
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var b = address.GetAddressBytes();
            return (b[0] & 0xFE) == 0xFC                       // fc00::/7, unique local
                || address.IsIPv6LinkLocal;
        }

        return false;
    }

    /// <summary>In Tailscale's ranges: 100.64.0.0/10, or fd7a:115c:a1e0::/48.</summary>
    public static bool IsTailscale(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        var b = address.GetAddressBytes();

        if (address.AddressFamily == AddressFamily.InterNetwork)
            return b[0] == 100 && b[1] is >= 64 and <= 127;

        return address.AddressFamily == AddressFamily.InterNetworkV6
            && b[0] == 0xFD && b[1] == 0x7A && b[2] == 0x11 && b[3] == 0x5C && b[4] == 0xA1 && b[5] == 0xE0;
    }

    /// <summary>Whether to answer a request from <paramref name="remote"/> that arrived
    /// on this Mac's own address <paramref name="local"/>.
    ///
    /// Private addresses, yes. A 100.64.0.0/10 address only when the request came in on
    /// the Mac's own Tailscale address — the same range is what a carrier hands out
    /// behind its shared address, and what arrives on Tailscale has been through
    /// Tailscale's own checks. And an address on the same subnet as one of the Mac's
    /// own network connections, but only a private one: a public IPv4 or global IPv6
    /// subnet, or a VPN's, is not "next door" in any sense that matters.</summary>
    public static bool IsNearby(IPAddress remote, IPAddress local) =>
        IsPrivate(remote)
        || (IsTailscale(remote) && IsTailscale(local))
        || OwnSubnets().Any(s => IsPrivate(s.Address) && SameSubnet(remote, s.Address, s.PrefixLength));

    /// <summary>Headers a proxy or tunnel adds. Our own requests never carry any of
    /// these, so one of them means the request came through something — Tailscale
    /// Funnel or Serve, cloudflared, ngrok — that would otherwise make the open internet
    /// look like this Mac itself.</summary>
    public static bool CameThroughAProxy(NameValueCollection headers)
    {
        foreach (var name in headers.AllKeys)
        {
            if (name is null) continue;
            if (ProxyHeaders.Contains(name)
                || name.StartsWith("Tailscale-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Cf-", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("Ngrok-", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static readonly HashSet<string> ProxyHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Forwarded", "Via", "X-Forwarded-For", "X-Forwarded-Host", "X-Forwarded-Proto",
        "X-Real-IP", "True-Client-IP", "X-Client-IP",
    };

    /// <summary>Who a wrong key is counted against. An IPv6 computer on the internet can
    /// take a fresh address from its /64 for every guess, so for a global address the
    /// /64 is what gets locked out.
    ///
    /// Not for link-local or unique-local addresses. Every device on a link shares
    /// fe80::/64 — that is how the Mac is reached by its .local name — and a home network
    /// or a whole tailnet shares one unique-local prefix, so grouping those would let one
    /// computer with a wrong key lock out everybody else. They are counted address by
    /// address, scope and all: only the network check lets them in at all, so there is
    /// no stranger behind them inventing addresses.</summary>
    public static string Who(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();

        var b = address.GetAddressBytes();
        if (address.IsIPv6LinkLocal || (b[0] & 0xFE) == 0xFC) return address.ToString();

        Array.Clear(b, 8, 8);
        return new IPAddress(b) + "/64";
    }

    /// <summary>Whether two addresses share their first <paramref name="prefixLength"/> bits.</summary>
    public static bool SameSubnet(IPAddress a, IPAddress b, int prefixLength)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (b.IsIPv4MappedToIPv6) b = b.MapToIPv4();
        if (a.AddressFamily != b.AddressFamily || prefixLength <= 0) return false;

        var x = a.GetAddressBytes();
        var y = b.GetAddressBytes();
        prefixLength = Math.Min(prefixLength, x.Length * 8);

        var whole = prefixLength / 8;
        for (var i = 0; i < whole; i++)
            if (x[i] != y[i]) return false;

        var rest = prefixLength % 8;
        if (rest == 0) return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (x[whole] & mask) == (y[whole] & mask);
    }

    private static IEnumerable<(IPAddress Address, int PrefixLength)> OwnSubnets()
    {
        System.Net.NetworkInformation.NetworkInterface[] nics;
        try
        {
            nics = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces();
        }
        catch (System.Net.NetworkInformation.NetworkInformationException)
        {
            yield break;
        }

        foreach (var nic in nics)
        {
            if (nic.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up) continue;
            foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                if (!IPAddress.IsLoopback(unicast.Address) && unicast.PrefixLength > 0)
                    yield return (unicast.Address, unicast.PrefixLength);
        }
    }
}

/// <summary>How many texts the relay will send in an hour and in a day.
///
/// Two reasons. Carriers watch personal numbers for bursts, and the computers asking
/// already space their texts out — this is the backstop for when two of them ask at
/// once. And if a key ever did leak, this is the most anybody could send before the
/// owner noticed.
///
/// Given a file, it remembers what was sent there, so restarting the relay — or the Mac
/// — does not hand out a fresh day's allowance. The file holds times and nothing else,
/// and only its owner can read it.</summary>
public sealed class SendAllowance
{
    private readonly int _perHour;
    private readonly int _perDay;
    private readonly TimeProvider _clock;
    private readonly string? _file;
    private readonly Queue<DateTimeOffset> _sent = new();
    private readonly Lock _gate = new();

    public SendAllowance(int perHour = 60, int perDay = 200, TimeProvider? clock = null, string? file = null)
    {
        _perHour = perHour;
        _perDay = perDay;
        _clock = clock ?? TimeProvider.System;
        _file = file;
        Load();
    }

    public int PerHour => _perHour;
    public int PerDay => _perDay;

    /// <summary>Takes one text from the allowance, or says which limit is spent.</summary>
    public bool TryTake(out string? reason, out int limit)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            Forget(now);

            if (_sent.Count >= _perDay)
            {
                (reason, limit) = (RelayReasons.Day, _perDay);
                return false;
            }

            if (_sent.Count(t => now - t < TimeSpan.FromHours(1)) >= _perHour)
            {
                (reason, limit) = (RelayReasons.Hour, _perHour);
                return false;
            }

            _sent.Enqueue(now);
            Save();
            (reason, limit) = (null, 0);
            return true;
        }
    }

    /// <summary>What is left, for the asking computer to show before it starts.</summary>
    public (int ThisHour, int Today) Remaining
    {
        get
        {
            lock (_gate)
            {
                var now = _clock.GetUtcNow();
                Forget(now);
                var day = Math.Max(0, _perDay - _sent.Count);
                var hour = Math.Max(0, _perHour - _sent.Count(t => now - t < TimeSpan.FromHours(1)));
                return (Math.Min(hour, day), day);
            }
        }
    }

    /// <summary>Texts sent since midnight on this Mac, for the menu-bar icon.</summary>
    public int SentToday
    {
        get
        {
            lock (_gate)
            {
                var midnight = new DateTimeOffset(_clock.GetLocalNow().Date, _clock.GetLocalNow().Offset);
                return _sent.Count(t => t >= midnight);
            }
        }
    }

    private void Forget(DateTimeOffset now)
    {
        while (_sent.Count > 0 && now - _sent.Peek() >= TimeSpan.FromDays(1)) _sent.Dequeue();
    }

    private static readonly long LatestTime = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    private void Load()
    {
        if (_file is null || !File.Exists(_file)) return;
        try
        {
            var now = _clock.GetUtcNow();
            foreach (var line in File.ReadLines(_file))
            {
                // A line that is not a time this can hold is skipped, not thrown over:
                // a damaged file must not stop the relay from starting at all.
                if (!long.TryParse(line.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var ms)
                    || ms > LatestTime) continue;
                var at = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                // A time in the future is a clock that was wrong; count it as now.
                if (at > now) at = now;
                if (now - at < TimeSpan.FromDays(1)) _sent.Enqueue(at);
            }

            var ordered = _sent.OrderBy(t => t).ToList();
            _sent.Clear();
            foreach (var t in ordered) _sent.Enqueue(t);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            YoursTruly.Core.Diagnostics.Log.Failure("relay.allowance.load", e);
        }
    }

    private void Save()
    {
        if (_file is null) return;
        try
        {
            OwnerOnlyFile.Write(_file, string.Join('\n',
                _sent.Select(t => t.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture))));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            YoursTruly.Core.Diagnostics.Log.Failure("relay.allowance.save", e);
        }
    }
}

/// <summary>Writes a small file only its owner can read or write — created that way from
/// the first byte rather than tightened afterwards, so there is no moment when anybody
/// else could open it.</summary>
public static class OwnerOnlyFile
{
    public static void Write(string path, string text)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(folder);
        var temporary = path + ".new";
        if (File.Exists(temporary)) File.Delete(temporary);

        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        using (var stream = new FileStream(temporary, options))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
            writer.Write(text);

        File.Move(temporary, path, overwrite: true);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
