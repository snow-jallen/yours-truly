using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Messaging.Mac;

namespace YoursTruly.Messaging.Relay;

/// <summary>Listens on the Mac for other copies of Yours Truly asking for a text to be
/// sent, and sends it through the Mac's Messages app.
///
/// Every request passes its checks before anything is sent: it comes from this network
/// or a Tailscale one and not through a proxy or tunnel, it is not a web page's, it is
/// signed with the key, freshly, and never seen before, and the hourly and daily
/// allowance is not spent. Texts go out one at a time, a few seconds apart, because
/// Messages drops them when pushed and a burst is what gets a personal number flagged.
///
/// Plain HTTP rather than HTTPS, deliberately. Over Tailscale the connection is already
/// encrypted end to end; on a home or office network the key never crosses it — each
/// request is signed with the key instead (<see cref="RelaySignature"/>), and so is each
/// answer — and a self-signed certificate would only teach people to click past a
/// warning. What a listener on the same network could see is who is being texted and
/// what it says, which is no more than they could see of an ordinary text.</summary>
public sealed class RelayServer : IAsyncDisposable
{
    private HttpListener _listener = new();
    private readonly string _host;
    private readonly string _key;
    private readonly IMessageSender _messages;
    private readonly SendAllowance _allowance;
    private readonly TimeProvider _clock;
    private readonly Func<IPAddress, IPAddress, bool> _allowed;
    private readonly string _version;
    private readonly Func<TimeSpan> _gap;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly SemaphoreSlim _connections = new(MostAtOnce, MostAtOnce);
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _wrongKeys = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);
    private long _nextSendAt;
    private long _startedAt = long.MinValue;
    private Task? _loop;

    /// <summary>Wrong keys allowed from one address in <see cref="LockoutWindow"/>
    /// before it is refused outright for the rest of that window.</summary>
    public const int WrongKeysAllowed = 5;
    public static readonly TimeSpan LockoutWindow = TimeSpan.FromMinutes(10);

    /// <summary>Requests handled at the same time. A household has a few computers;
    /// anything more is somebody trying to tie the Mac up.</summary>
    public const int MostAtOnce = 8;

    /// <summary>How many addresses with wrong keys are remembered. The network check
    /// keeps strangers out already; this keeps a neighbour from filling the Mac's
    /// memory by inventing addresses.</summary>
    public const int MostRemembered = 1024;

    /// <summary>How long a text waits for the one before it. Longer and it is better to
    /// tell the computer asking to try again than to keep it waiting.</summary>
    public static readonly TimeSpan QueuePatience = TimeSpan.FromSeconds(45);

    /// <summary>How long a send may take, above the Messages app's own minute.</summary>
    public static readonly TimeSpan SendPatience = TimeSpan.FromSeconds(75);

    /// <summary>How long the body of a request may take to arrive.</summary>
    public static readonly TimeSpan ReadPatience = TimeSpan.FromSeconds(10);

    /// <summary>The same 2-to-11-second spacing the computers asking use, kept here too,
    /// because two of them asking at once would otherwise get two texts out of this
    /// Mac within a second of each other. Pacing belongs to the route, and this is the
    /// route's last stop before the carrier.</summary>
    public static TimeSpan RandomGap() => TimeSpan.FromMilliseconds(Random.Shared.Next(2_000, 11_001));

    /// <param name="port">Which port to listen on. 0 picks a free one, which
    /// <see cref="Port"/> then reports once <see cref="Start"/> has returned.</param>
    /// <param name="host">Which addresses to listen on: "*" for all of them, which is
    /// what the Mac does, or "localhost" in the tests.</param>
    /// <param name="allowed">Whether to answer a request from the first address that
    /// arrived on the second, this Mac's own. <see cref="NetworkScope.IsNearby"/> unless
    /// a test says otherwise.</param>
    /// <param name="gap">How long to leave after each text before the next. A fresh
    /// <see cref="RandomGap"/> each time unless a test says otherwise.</param>
    public RelayServer(
        string key,
        IMessageSender messages,
        SendAllowance? allowance = null,
        int port = RelayProtocol.DefaultPort,
        string host = "*",
        TimeProvider? clock = null,
        Func<IPAddress, IPAddress, bool>? allowed = null,
        string version = "",
        Func<TimeSpan>? gap = null)
    {
        if (RelayKey.Normalise(key).Length == 0)
            throw new ArgumentException("The relay needs a key before it can start.", nameof(key));

        _key = key;
        _messages = messages;
        _allowance = allowance ?? new SendAllowance();
        _clock = clock ?? TimeProvider.System;
        _allowed = allowed ?? NetworkScope.IsNearby;
        _version = version;
        _gap = gap ?? RandomGap;
        _host = host;
        Port = port;
    }

    public int Port { get; private set; }

    /// <summary>Switched from the menu-bar icon. While paused every request to send is
    /// refused with a reason, so the computer asking can say so in words.</summary>
    public bool Paused { get; set; }

    public SendAllowance Allowance => _allowance;

    /// <summary>Raised after each text, sent or not, so the menu-bar icon can keep count.</summary>
    public event Action<bool>? TextHandled;

    public void Start()
    {
        if (Port != 0)
        {
            Listen(Port);
        }
        else
        {
            // HttpListener cannot be asked for "any free port" the way a socket can, and
            // finding one first and then listening on it races with everything else
            // doing the same. So: pick one, try it, and pick another if it is taken.
            for (var attempt = 0; ; attempt++)
            {
                var port = Random.Shared.Next(49152, 65535);
                try
                {
                    Listen(port);
                    Port = port;
                    break;
                }
                catch (HttpListenerException) when (attempt < 50)
                {
                }
            }
        }

        // Requests signed before now are refused: the one-time numbers seen before a
        // restart are gone, and a request copied off the network a moment before it
        // would otherwise still be fresh enough to send again.
        _startedAt = _clock.GetUtcNow().ToUnixTimeSeconds();
        _loop = Task.Run(LoopAsync);
    }

    private void Listen(int port)
    {
        var listener = new HttpListener();
        listener.Prefixes.Add($"http://{_host}:{port}/");
        try
        {
            listener.Start();
        }
        catch
        {
            listener.Close();
            throw;
        }
        _listener.Close();
        _listener = listener;
    }

    private async Task LoopAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception) when (!_listener.IsListening)
            {
                return;
            }
            catch (HttpListenerException e)
            {
                Log.Failure("relay.accept", e);
                continue;
            }

            if (!_connections.Wait(0))
            {
                Log.Record("relay.refused", Log.Details(("why", "busy")));
                _ = Task.Run(() => AnswerQuietlyAsync(context, HttpStatusCode.ServiceUnavailable,
                    new RelayAnswer { Reason = RelayReasons.Busy }));
                continue;
            }

            _ = Task.Run(async () =>
            {
                try { await HandleAsync(context); }
                finally { _connections.Release(); }
            });
        }
    }

    private async Task HandleAsync(HttpListenerContext context)
    {
        try
        {
            var (status, answer, signOver) = await AnswerAsync(context.Request);
            await WriteAsync(context.Response, status, answer, signOver);
        }
        catch (Exception e)
        {
            Log.Failure("relay.request", e);
            try { context.Response.Abort(); } catch (Exception) { /* already gone */ }
        }
    }

    private async Task AnswerQuietlyAsync(HttpListenerContext context, HttpStatusCode status, RelayAnswer answer)
    {
        try { await WriteAsync(context.Response, status, answer, nonce: null); }
        catch (Exception) { try { context.Response.Abort(); } catch (Exception) { /* already gone */ } }
    }

    /// <summary>The answer, and the one-time number to sign it over — only once the
    /// request's own signature has been checked. A refusal made before then goes
    /// unsigned: signing it would hand anybody who relays a request a refusal signed
    /// over that request's number, to show the computer asking while the request itself
    /// goes on to the Mac and is sent.</summary>
    private async Task<(HttpStatusCode, RelayAnswer, string? SignOver)> AnswerAsync(HttpListenerRequest request)
    {
        var (status, answer, verified) = await CheckAndAnswerAsync(request);
        return (status, answer, verified ? request.Headers[RelaySignature.NonceHeader] : null);
    }

    private async Task<(HttpStatusCode, RelayAnswer, bool Verified)> CheckAndAnswerAsync(HttpListenerRequest request)
    {
        static (HttpStatusCode, RelayAnswer, bool) Unchecked(HttpStatusCode status, RelayAnswer answer) => (status, answer, false);

        // 1. Where it came from. Before anything else, and not counted against anybody.
        if (!_allowed(request.RemoteEndPoint.Address, request.LocalEndPoint.Address)
            || NetworkScope.CameThroughAProxy(request.Headers))
        {
            Log.Record("relay.refused", Log.Details(("why", "not-private")));
            return Unchecked(HttpStatusCode.Forbidden, new RelayAnswer { Reason = RelayReasons.NotPrivate });
        }

        // 2. A web page. Any page open in a browser on this network can make requests
        // here, and without this a handful of them could lock a computer out. Yours
        // Truly never sends these headers; a browser always does.
        if (FromABrowser(request))
        {
            Log.Record("relay.refused", Log.Details(("why", "browser")));
            return Unchecked(HttpStatusCode.Forbidden, new RelayAnswer { Reason = RelayReasons.BadRequest });
        }

        var who = NetworkScope.Who(request.RemoteEndPoint.Address);
        if (LockedOut(who))
            return Unchecked(HttpStatusCode.TooManyRequests, new RelayAnswer { Reason = RelayReasons.LockedOut });

        // 3. The key itself, the old way. Never compared, so it can be neither guessed
        // at nor counted: the computer sending it just needs updating.
        if (request.Headers["Authorization"] is not null)
        {
            Log.Record("relay.refused", Log.Details(("why", "update")));
            return Unchecked(HttpStatusCode.Unauthorized, new RelayAnswer
            {
                Sent = false, Reason = RelayReasons.Update, Error = RelayReasons.UpdateSentence,
            });
        }

        // 4. No signature at all is nobody trying the key, so it is not counted either.
        var nonce = request.Headers[RelaySignature.NonceHeader];
        var signature = request.Headers[RelaySignature.SignatureHeader];
        if (!RelaySignature.IsNonce(nonce) || signature is null
            || !RelaySignature.TryReadTime(request.Headers[RelaySignature.TimeHeader], out var time))
        {
            Log.Record("relay.refused", Log.Details(("why", "unsigned")));
            return Unchecked(HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.WrongKey });
        }

        var body = await ReadAsync(request);
        if (body is null)
            return Unchecked(HttpStatusCode.BadRequest, new RelayAnswer { Reason = RelayReasons.BadRequest });

        // 5. The signature: this is a key being tried, so a wrong one counts.
        var path = request.Url?.AbsolutePath ?? "";
        var expected = RelaySignature.ForRequest(_key, request.HttpMethod, path, time, nonce!, body);
        if (!RelaySignature.Same(signature, expected))
        {
            RememberWrongKey(who);
            Log.Record("relay.refused", Log.Details(("why", "wrong-key")));
            return Unchecked(HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.WrongKey });
        }

        // 6. Fresh, and never seen before.
        var now = _clock.GetUtcNow();
        if ((now - DateTimeOffset.FromUnixTimeSeconds(time)).Duration() > RelaySignature.Skew)
        {
            Log.Record("relay.refused", Log.Details(("why", "clock")));
            return (HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.Clock }, true);
        }

        if (time < _startedAt)
        {
            Log.Record("relay.refused", Log.Details(("why", "before-start")));
            return (HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.BeforeStart }, true);
        }

        if (!FirstSighting(nonce!, now))
        {
            Log.Record("relay.refused", Log.Details(("why", "replay")));
            return (HttpStatusCode.Unauthorized, new RelayAnswer { Reason = RelayReasons.Replay }, true);
        }

        if (request.HttpMethod == "GET" && path == RelayProtocol.PingPath)
        {
            var (hour, day) = _allowance.Remaining;
            return (HttpStatusCode.OK, new RelayAnswer
            {
                App = "Yours Truly", Version = _version, Paused = Paused, HourLeft = hour, DayLeft = day,
            }, true);
        }

        if (request.HttpMethod == "POST" && path == RelayProtocol.TextPath)
        {
            var (status, answer) = await SendAsync(body);
            return (status, answer, true);
        }

        return (HttpStatusCode.NotFound, new RelayAnswer { Reason = RelayReasons.BadRequest }, true);
    }

    private async Task<(HttpStatusCode, RelayAnswer)> SendAsync(byte[] body)
    {
        var asked = Parse(body);
        if (asked is not { To: { Length: > 0 } to, Text: { Length: > 0 } text } || text.Length > RelayProtocol.LongestText)
            return (HttpStatusCode.BadRequest, new RelayAnswer { Reason = RelayReasons.BadRequest });

        if (Paused)
            return (HttpStatusCode.ServiceUnavailable, new RelayAnswer { Reason = RelayReasons.Paused });

        using var queue = new CancellationTokenSource(QueuePatience);
        try
        {
            await _oneAtATime.WaitAsync(queue.Token);
        }
        catch (OperationCanceledException)
        {
            Log.Record("relay.refused", Log.Details(("why", "busy")));
            return (HttpStatusCode.ServiceUnavailable, new RelayAnswer { Reason = RelayReasons.Busy });
        }

        try
        {
            if (Paused)
                return (HttpStatusCode.ServiceUnavailable, new RelayAnswer { Reason = RelayReasons.Paused });

            if (!_allowance.TryTake(out var spent, out var limit))
            {
                Log.Record("relay.refused", Log.Details(("why", spent)));
                return (HttpStatusCode.TooManyRequests, new RelayAnswer { Reason = spent, Limit = limit });
            }

            // Only ever touched inside the lock, so it needs nothing more.
            var due = _nextSendAt;
            var ticks = Stopwatch.GetTimestamp();
            if (due > ticks) await Task.Delay(Stopwatch.GetElapsedTime(ticks, due));

            SendOutcome outcome;
            using (var sending = new CancellationTokenSource(SendPatience))
            {
                try
                {
                    outcome = await _messages.SendAsync(to, new OutgoingMessage("", text), sending.Token);
                }
                catch (OperationCanceledException)
                {
                    // Messages had it when it went quiet, so it may have gone.
                    outcome = SendOutcome.Unknown("Messages did not answer in time.") with { Reason = MessagesReasons.NoAnswer };
                }
            }

            _nextSendAt = Stopwatch.GetTimestamp() + (long)(_gap().TotalSeconds * Stopwatch.Frequency);
            var sent = outcome.Status == SendStatus.Sent;

            // Never the number or the words: see CLAUDE.md, Logging.
            Log.Record("relay.text", Log.Details(
                ("to", Redact.Address(to)), ("body", Redact.Text(text)), ("sent", sent),
                ("reason", outcome.Reason), ("result", Redact.Failure(outcome.Error))));
            TextHandled?.Invoke(sent);

            var (hour, day) = _allowance.Remaining;
            return sent
                ? (HttpStatusCode.OK, new RelayAnswer { Sent = true, HourLeft = hour, DayLeft = day })
                : (HttpStatusCode.UnprocessableEntity, new RelayAnswer
                {
                    Sent = false,
                    Reason = outcome.Reason is { } why && MessagesReasons.All.Contains(why) ? why : MessagesReasons.Refused,
                    HourLeft = hour,
                    DayLeft = day,
                });
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    // --- who is asking -----------------------------------------------------------------

    /// <summary>A browser always says which page a request came from, or at least that
    /// it is a fetch, and can only send JSON after asking permission first — which this
    /// never grants.</summary>
    private static bool FromABrowser(HttpListenerRequest request)
    {
        if (request.Headers["Origin"] is not null || request.Headers["Referer"] is not null) return true;
        if (request.Headers.AllKeys.Any(k => k is not null && k.StartsWith("Sec-Fetch-", StringComparison.OrdinalIgnoreCase)))
            return true;

        if (request.HttpMethod != "POST") return false;
        var type = request.ContentType ?? "";
        var semicolon = type.IndexOf(';');
        var media = (semicolon >= 0 ? type[..semicolon] : type).Trim();
        return !media.Equals("application/json", StringComparison.OrdinalIgnoreCase);
    }

    private bool LockedOut(string who)
    {
        if (!_wrongKeys.TryGetValue(who, out var times)) return false;
        lock (times)
        {
            Forget(times);
            return times.Count >= WrongKeysAllowed;
        }
    }

    private void RememberWrongKey(string who)
    {
        if (_wrongKeys.Count >= MostRemembered) Prune();

        var times = _wrongKeys.GetOrAdd(who, _ => new Queue<DateTimeOffset>());
        lock (times)
        {
            Forget(times);
            times.Enqueue(_clock.GetUtcNow());
        }
    }

    /// <summary>Drops every address whose wrong keys have aged out, and if that is not
    /// enough, the ones whose last wrong key was longest ago.</summary>
    private void Prune()
    {
        foreach (var (who, times) in _wrongKeys)
            lock (times)
            {
                Forget(times);
                if (times.Count == 0) _wrongKeys.TryRemove(who, out _);
            }

        if (_wrongKeys.Count < MostRemembered) return;

        var oldest = _wrongKeys
            .Select(p => { lock (p.Value) return (p.Key, Last: p.Value.Count > 0 ? p.Value.Last() : DateTimeOffset.MinValue); })
            .OrderBy(p => p.Last)
            .Take(_wrongKeys.Count - MostRemembered / 2)
            .ToList();
        foreach (var (who, _) in oldest) _wrongKeys.TryRemove(who, out _);
    }

    private void Forget(Queue<DateTimeOffset> times)
    {
        var now = _clock.GetUtcNow();
        while (times.Count > 0 && now - times.Peek() >= LockoutWindow) times.Dequeue();
    }

    /// <summary>Remembers a one-time number for as long as a request carrying it could
    /// still pass the time check, and says whether it was new. Only properly signed
    /// requests get this far, so only somebody with the key can fill it.</summary>
    private bool FirstSighting(string nonce, DateTimeOffset now)
    {
        if (_seen.Count > 10_000)
            foreach (var (old, at) in _seen)
                if (now - at > RelaySignature.Skew * 2) _seen.TryRemove(old, out _);

        return _seen.TryAdd(nonce.ToLowerInvariant(), now);
    }

    // --- reading and writing ------------------------------------------------------

    private static async Task<byte[]?> ReadAsync(HttpListenerRequest request)
    {
        if (request.ContentLength64 > RelayProtocol.LargestBody) return null;

        var buffer = new byte[RelayProtocol.LargestBody + 1];
        var read = 0;
        try
        {
            using var patience = new CancellationTokenSource(ReadPatience);
            int got;
            while (read < buffer.Length
                   && (got = await request.InputStream.ReadAsync(buffer.AsMemory(read), patience.Token)
                       .AsTask().WaitAsync(patience.Token)) > 0)
                read += got;
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        return read > RelayProtocol.LargestBody ? null : buffer[..read];
    }

    private static RelayTextRequest? Parse(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<RelayTextRequest>(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions Quiet = new()
    {
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Every answer to a request whose signature was accepted is signed over its
    /// one-time number, so the computer asking knows this Mac — the one with the key —
    /// wrote it. Anything else goes unsigned, and the computer asking does not take it
    /// as proof that nothing was sent.</summary>
    private async Task WriteAsync(HttpListenerResponse response, HttpStatusCode status, RelayAnswer answer, string? nonce)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(answer, Quiet));
        response.StatusCode = (int)status;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength64 = bytes.Length;

        // The time goes on every answer, signed or not: it is how the computer asking
        // tells this Mac's unsigned refusals from a Mac too old to sign anything.
        var time = _clock.GetUtcNow().ToUnixTimeSeconds();
        response.Headers[RelaySignature.TimeHeader] = time.ToString(CultureInfo.InvariantCulture);
        if (nonce is not null)
            response.Headers[RelaySignature.SignatureHeader] =
                RelaySignature.ForAnswer(_key, (int)status, time, nonce, bytes);

        await response.OutputStream.WriteAsync(bytes);
        response.Close();
    }

    public async ValueTask DisposeAsync()
    {
        if (_listener.IsListening) _listener.Stop();
        if (_loop is not null) await _loop;
        _listener.Close();
        _oneAtATime.Dispose();
        _connections.Dispose();
    }
}
