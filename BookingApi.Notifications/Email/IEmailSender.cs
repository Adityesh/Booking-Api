namespace BookingApi.Notifications.Email;

/// <summary>
/// Sends one plain-text email. Kept behind an interface so the handler can be tested
/// against the real database without an SMTP server.
/// </summary>
public interface IEmailSender
{
    Task SendAsync(string to, string subject, string body, CancellationToken token);
}
