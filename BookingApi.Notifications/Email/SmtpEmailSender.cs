using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace BookingApi.Notifications.Email;

public sealed class SmtpEmailSender(IOptions<SmtpSettings> options) : IEmailSender
{
    private readonly SmtpSettings _settings = options.Value;

    public async Task SendAsync(string to, string subject, string body, CancellationToken token)
    {
        var mail = new MimeMessage();
        mail.From.Add(new MailboxAddress(_settings.FromName, _settings.From));
        mail.To.Add(MailboxAddress.Parse(to));
        mail.Subject = subject;
        mail.Body = new TextPart("plain") { Text = body };

        // MailKit's SmtpClient is not thread-safe: one client per send. The worker sends a few
        // emails per booking change, so the cost of a new connection is irrelevant here.
        using var client = new SmtpClient { Timeout = _settings.TimeoutSeconds * 1000 };

        // Mailpit (development) speaks plain SMTP. A real provider would use StartTls on 587
        // plus AuthenticateAsync with credentials from configuration.
        await client.ConnectAsync(_settings.Host, _settings.Port, SecureSocketOptions.None, token);
        // MailKit 5 sends a SendRequest (message + optional envelope sender/recipients),
        // not the MimeMessage directly as 4.x did.
        await client.SendAsync(new SendRequest(mail), token);
        await client.DisconnectAsync(quit: true, token);
    }
}
