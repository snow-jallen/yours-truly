using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;
using YoursTruly.Messaging.Settings;
using YoursTruly.Messaging.Twilio;

namespace YoursTruly.Messaging.Android;

/// <summary>Sends texts by asking a gateway app on the user's own Android phone, the
/// way Phone Link asks the phone rather than sending anything itself.
///
/// Local-server mode only: the app talks to the phone over the home network and the
/// numbers never reach anybody else's server. The same trade as the Mac route — the
/// message genuinely comes from the user's own number and replies arrive in their own
/// Messages app, but a personal line is for person-to-person texting, so this is for a
/// ward or a committee rather than all 427 people.</summary>
public sealed class AndroidGatewayTextSender(HttpClient http, AndroidGatewaySettings settings) : IMessageSender
{
    /// <summary>How long the phone has to answer. It is on the same network and only
    /// queues the text, so this is generous.</summary>
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    public Channel Channel => Channel.Text;

    public bool IsConfigured => settings.IsComplete;

    public async Task<SendOutcome> SendAsync(
        string address, OutgoingMessage message, CancellationToken cancellation = default)
    {
        if (!IsConfigured)
            return SendOutcome.Stopped(
                "Yours Truly does not know where your phone is yet. Open the SMS Gateway app, turn Local Server on, and copy its address and sign-in details onto the Setup screen.");

        if (!PhoneNumbers.IsDiallable(address))
            return SendOutcome.Failed(PhoneNumbers.Complaint(address));

        // The gateway signs in with a username and password in every request, and over
        // http:// anybody between here and the phone can read them. That is fine across
        // a home network and not across the internet.
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var endpoint))
            return SendOutcome.Stopped(
                "The phone's address on the Setup screen is not one Yours Truly can use. Copy it again from the SMS Gateway app — it looks like http://192.168.1.44:8080.");
        if (!PlainHttp.IsSafe(endpoint))
            return SendOutcome.Stopped(
                "Your phone's address is not on your own network, and texting through the phone is only for a trusted home network: over the internet its password would travel unprotected. Use the address the SMS Gateway app shows while the phone is on the same Wi-Fi as this computer, or a Tailscale address.");

        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        patience.CancelAfter(Patience);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(new
                {
                    textMessage = new { text = message.Body },
                    phoneNumbers = new[] { address.Trim() },
                }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Credentials);

            using var response = await http.SendAsync(request, patience.Token);
            var body = await response.Content.ReadAsStringAsync(patience.Token);

            if (response.IsSuccessStatusCode) return SendOutcome.Sent(IdFrom(body));

            // What the phone said goes to the log, masked, and nowhere else.
            Log.Record("android.refused", Log.Details(
                ("status", (int)response.StatusCode), ("said", Redact.Failure(Trim(body)))));
            return Explain(response.StatusCode, address);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException failure) when (NeverArrived.Is(failure))
        {
            return SendOutcome.Stopped(
                $"Yours Truly could not reach your phone at {settings.BaseUrl}. Check the phone is awake, on the same Wi-Fi as this computer, and that the SMS Gateway app still shows Local Server as on — its address changes when it rejoins the network.");
        }
        catch (Exception failure) when (failure is HttpRequestException or TimeoutException or OperationCanceledException)
        {
            // The request may have reached the phone and been queued before the answer
            // was lost, so this is not a failure that "Try again" should send twice.
            return SendOutcome.Unknown(
                $"Your phone stopped answering while it was being asked to text {address.Trim()}, so it may or may not have sent it. Look in the phone's Messages app before sending to this person again, and check the phone is awake and on the same Wi-Fi as this computer.")
                with { StopsRoute = true };
        }
        catch (Exception failure)
        {
            Log.Failure("android.send", failure);
            return SendOutcome.Stopped(
                "Yours Truly could not reach your phone. Check the address on the Setup screen matches what the SMS Gateway app shows, then try again.");
        }
    }

    public async Task<CredentialCheck> TestAsync(string address, CancellationToken cancellation = default)
    {
        if (!IsConfigured)
            return CredentialCheck.Broken("Fill in your phone's address and sign-in details first, then try again.");

        if (string.IsNullOrWhiteSpace(address))
            return CredentialCheck.Broken("Type your own mobile number into \u2018Your mobile\u2019 at the top of the Setup screen, so the test has somewhere to go.");

        var outcome = await SendAsync(
            address,
            new OutgoingMessage("", "This is a test from Yours Truly, sent through the gateway app on your own phone. Nobody else was sent anything."),
            cancellation);

        return outcome.Status == SendStatus.Sent
            ? CredentialCheck.Working($"Your phone accepted a test message for {address}. It should arrive in a moment.")
            : CredentialCheck.Broken(outcome.Error ?? "Your phone would not send the test message.");
    }

    /// <summary>The address as the app shows it, tolerating a trailing slash, spaces,
    /// and a missing http:// on the front.</summary>
    private string Endpoint
    {
        get
        {
            var root = settings.BaseUrl.Trim().TrimEnd('/');
            if (!root.Contains("://", StringComparison.Ordinal)) root = $"http://{root}";
            return $"{root}/message";
        }
    }

    private string Credentials =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes($"{settings.Username}:{settings.Password}"));

    private static string? IdFrom(string body)
    {
        try
        {
            return JsonDocument.Parse(body).RootElement.TryGetProperty("id", out var id)
                ? id.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Plain sentences only. What the gateway app said is in the log; it is its
    /// own jargon and a status number, and neither tells anybody what to do.</summary>
    private static SendOutcome Explain(HttpStatusCode status, string address) => status switch
    {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => SendOutcome.Stopped(
            "Your phone did not accept the username and password. The SMS Gateway app shows them under Local Server — it changes them if you reinstall it."),

        HttpStatusCode.NotFound => SendOutcome.Stopped(
            "That address reached something, but not the SMS Gateway app. Check the address on the Setup screen matches what the app shows, including the port."),

        HttpStatusCode.BadRequest => SendOutcome.Failed(
            $"Your phone refused to send to {address}. Check the number on this person's page; if it is right, open the SMS Gateway app on the phone and look for what went wrong there."),

        _ => SendOutcome.Failed(
            $"Your phone would not send to {address}. Open the SMS Gateway app on the phone, check Local Server is still on and the app is up to date, and try again."),
    };

    private static string Trim(string body) =>
        body.Length <= 200 ? body.Trim() : body[..200].Trim() + "…";
}
