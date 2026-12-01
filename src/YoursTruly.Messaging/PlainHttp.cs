using System.Net;
using YoursTruly.Messaging.Relay;

namespace YoursTruly.Messaging;

/// <summary>Whether an http:// address — not https:// — is somewhere a password may be
/// sent in the clear.
///
/// Only an address that cannot be on the open internet: this computer, a private or
/// link-local address, a Tailscale one (which Tailscale encrypts end to end), or a name
/// that only means something on a home network or a tailnet. Anything else may cross
/// the internet, and over plain HTTP the password would cross it readable.</summary>
public static class PlainHttp
{
    public static bool IsSafe(Uri address)
    {
        if (!address.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase)) return true;

        var host = address.IdnHost.Trim('[', ']').TrimEnd('.');
        if (IPAddress.TryParse(host, out var ip))
            return NetworkScope.IsPrivate(ip) || NetworkScope.IsTailscale(ip);

        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;

        // A single word ("office-mac") is a name on this network, or Tailscale's
        // MagicDNS short name; these endings are the same on purpose.
        return !host.Contains('.', StringComparison.Ordinal)
            || EndsWith(host, ".local")
            || EndsWith(host, ".ts.net")
            || EndsWith(host, ".home.arpa")
            || EndsWith(host, ".lan")
            || EndsWith(host, ".internal");
    }

    private static bool EndsWith(string host, string ending) =>
        host.EndsWith(ending, StringComparison.OrdinalIgnoreCase);
}
