using System.Net.Http;
using System.Net.Sockets;

namespace YoursTruly.Messaging;

/// <summary>Whether a request that failed can be known never to have arrived.
///
/// That decides between two very different records. A request that never got as far as
/// the other end sent nothing, so the honest answer is "not sent" and trying again is
/// safe. One that failed after it arrived — the answer was cut off, the connection
/// dropped while the far end was still working on it — may have been acted on, and
/// sending it again could send the message twice.</summary>
public static class NeverArrived
{
    /// <summary>True only for failures that happen before a request is on its way: the
    /// name did not resolve, nothing answered the connection, the secure connection
    /// could not be set up. Anything else is treated as possibly having arrived.</summary>
    public static bool Is(HttpRequestException failure)
    {
        if (failure.HttpRequestError is HttpRequestError.NameResolutionError
            or HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError
            or HttpRequestError.ProxyTunnelError)
            return true;

        for (Exception? inner = failure.InnerException; inner is not null; inner = inner.InnerException)
            if (inner is SocketException
                {
                    SocketErrorCode: SocketError.ConnectionRefused or SocketError.HostNotFound
                    or SocketError.HostUnreachable or SocketError.NetworkUnreachable
                    or SocketError.TryAgain or SocketError.NoData,
                })
                return true;

        return false;
    }
}
