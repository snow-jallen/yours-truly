using YoursTruly.Core.Domain;
using YoursTruly.Messaging;
using YoursTruly.Messaging.Email;
using YoursTruly.Messaging.Settings;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace YoursTruly.Tests;

public sealed class EmailSenderTests
{
    private sealed class FakeSmtp(Exception? throws = null) : ISmtpTransport
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];

        public Task SendAsync(EmailSettings settings, string to, string subject, string body, CancellationToken ct)
        {
            if (throws is not null) return Task.FromException(throws);
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    private static readonly EmailSettings Configured = new()
    {
        Address = "club.mailbox@gmail.com",
        AppPassword = "abcd efgh ijkl mnop",
    };

    private static OutgoingMessage Message =>
        new("Stake singles dinner", "Friday at 6:30 at the stake center.");

    private static EmailSender Sender(ISmtpTransport transport, EmailSettings? settings = null) =>
        new(transport, settings ?? Configured);

    [Fact]
    public async Task Sends_the_message_to_the_address_given()
    {
        var smtp = new FakeSmtp();
        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Equal(SendStatus.Sent, outcome.Status);
        var sent = Assert.Single(smtp.Sent);
        Assert.Equal("verity@example.com", sent.To);
        Assert.Equal("Stake singles dinner", sent.Subject);
    }

    [Fact]
    public async Task Says_what_to_do_when_no_account_has_been_set_up()
    {
        var sender = Sender(new FakeSmtp(), new EmailSettings());
        Assert.False(sender.IsConfigured);

        var outcome = await sender.SendAsync("verity@example.com", Message);

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("Setup", outcome.Error!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("ask her sister")]
    [InlineData("two@at@example.com")]
    [InlineData("nodomain@")]
    [InlineData("@example.com")]
    public async Task Refuses_something_that_is_not_an_email_address(string rubbish)
    {
        var smtp = new FakeSmtp();
        var outcome = await Sender(smtp).SendAsync(rubbish, Message);

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Empty(smtp.Sent);
    }

    [Fact]
    public async Task An_account_password_where_an_app_password_belongs_says_exactly_that()
    {
        var smtp = new FakeSmtp(new AuthenticationException("535: 5.7.8 Username and Password not accepted"));
        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("app password", outcome.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("2-Step Verification", outcome.Error!, StringComparison.Ordinal);

        // The status code is exactly what the user must never be handed.
        Assert.DoesNotContain("5.7.8", outcome.Error!, StringComparison.Ordinal);
    }

    /// <summary>Somebody who types their Outlook address in will be refused whatever
    /// password they try. Sending them off to make a Google app password is advice
    /// that cannot work, so the screen says what the real problem is.</summary>
    [Theory]
    [InlineData("outlook.com")]
    [InlineData("hotmail.co.uk")]
    [InlineData("icloud.com")]
    public async Task A_non_google_address_is_told_it_cannot_send_through_gmail(string domain)
    {
        var smtp = new FakeSmtp(new AuthenticationException("535: 5.7.8 Username and Password not accepted"));
        var outcome = await Sender(smtp, Configured with { Address = "me" + "@" + domain }).SendAsync("verity@example.com", Message);

        Assert.Equal(
            $"Yours Truly can only send through Gmail at the moment, so {(domain[0] is 'o' or 'i' ? "an" : "a")} {domain} address won’t work here. Use a Gmail or Google Workspace address instead.",
            outcome.Error);
    }

    [Fact]
    public async Task A_rejected_certificate_says_so_without_quoting_the_connection()
    {
        // MailKit reports the real cause only in the innermost exception; the outer one
        // says nothing but "an error occurred". The cause is named in plain words; its
        // own wording is for the log.
        var handshake = new SslHandshakeException(
            "An error occurred while attempting to establish an SSL or TLS connection.",
            new System.Security.Authentication.AuthenticationException(
                "The remote certificate was rejected by the provided RemoteCertificateValidationCallback."));

        var outcome = await Sender(new FakeSmtp(handshake)).SendAsync("verla@example.com", Message);

        Assert.Contains("certificate it was shown was rejected", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("antivirus", outcome.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("alternative port", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("RemoteCertificateValidationCallback", outcome.Error!, StringComparison.Ordinal);
        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task A_refusal_nothing_here_recognises_does_not_quote_the_mail_server()
    {
        var smtp = new FakeSmtp(new SmtpCommandException(
            SmtpErrorCode.MessageNotAccepted, (SmtpStatusCode)554, "5.7.1 Message rejected under policy XYZ-42"));

        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("refused the message to verity@example.com", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("5.7.1", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("XYZ-42", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_nothing_here_recognises_does_not_quote_the_exception()
    {
        var smtp = new FakeSmtp(new InvalidOperationException("Internal MailKit state 0x80131509"));

        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Contains("does not recognise the reason", outcome.Error!, StringComparison.Ordinal);
        Assert.DoesNotContain("0x80131509", outcome.Error!, StringComparison.Ordinal);
        Assert.False(outcome.StopsRoute);
    }

    [Fact]
    public async Task A_wrong_password_stops_the_rest_of_the_email_going_the_same_way()
    {
        var smtp = new FakeSmtp(new AuthenticationException("535: 5.7.8 Username and Password not accepted"));

        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.True(outcome.StopsRoute);
    }

    [Fact]
    public async Task No_connection_reads_as_no_connection()
    {
        var smtp = new FakeSmtp(new System.Net.Sockets.SocketException(60));
        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Equal(SendStatus.Failed, outcome.Status);
        Assert.Contains("internet", outcome.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Hitting_the_daily_cap_says_what_already_went_out()
    {
        var smtp = new FakeSmtp(new SmtpCommandException(
            SmtpErrorCode.MessageNotAccepted, (SmtpStatusCode)452, "4.7.0 too many messages"));

        var outcome = await Sender(smtp).SendAsync("verity@example.com", Message);

        Assert.Contains("Everything sent so far has gone out", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("500", outcome.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_recipient_points_at_the_address_not_the_account()
    {
        var smtp = new FakeSmtp(new SmtpCommandException(
            SmtpErrorCode.RecipientNotAccepted, (SmtpStatusCode)550, "No such user"));

        var outcome = await Sender(smtp).SendAsync("wrong@example.com", Message);

        Assert.Contains("wrong@example.com", outcome.Error!, StringComparison.Ordinal);
        Assert.Contains("spelling", outcome.Error!, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task The_test_button_sends_a_real_message_to_the_users_own_address()
    {
        var smtp = new FakeSmtp();
        var check = await Sender(smtp).TestAsync("");

        Assert.True(check.Ok);
        Assert.Equal("club.mailbox@gmail.com", Assert.Single(smtp.Sent).To);
        Assert.Contains("club.mailbox@gmail.com", check.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_test_button_reports_the_same_plain_language_when_it_fails()
    {
        var smtp = new FakeSmtp(new AuthenticationException("535"));
        var check = await Sender(smtp).TestAsync("");

        Assert.False(check.Ok);
        Assert.Contains("app password", check.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Stopping_a_send_is_not_recorded_as_a_delivery_failure()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var smtp = new FakeSmtp(new OperationCanceledException());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Sender(smtp).SendAsync("verity@example.com", Message, cancelled.Token));
    }

    [Fact]
    public void Email_is_the_channel_it_reports()
    {
        Assert.Equal(Channel.Email, Sender(new FakeSmtp()).Channel);
    }
}
