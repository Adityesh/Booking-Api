using System.Net.Sockets;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Email;
using BookingApi.Notifications.Formatting;
using BookingApi.Notifications.Messages;
using JasperFx.Core;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.EntityFrameworkCore;
using Wolverine.ErrorHandling;
using Wolverine.Runtime.Handlers;

namespace BookingApi.Notifications.Handlers;

public class SendNotificationEmailHandler
{
    // Wolverine calls this once while building the handler. These failures are usually temporary
    // (SMTP server down, connection dropped, 4xx reply), so retry with growing pauses; after the
    // third failure the message moves to wolverine_notifications.wolverine_dead_letters.
    // Any other exception (a bug) is not retried and dead-letters straight away.
    public static void Configure(HandlerChain chain)
    {
        chain.OnException<SocketException>()
            .Or<IOException>()
            .Or<SmtpCommandException>()
            .Or<SmtpProtocolException>()
            .Or<ServiceNotConnectedException>()
            .Or<TimeoutException>()
            .RetryWithCooldown(1.Seconds(), 5.Seconds(), 30.Seconds());
    }

    public async Task Handle(SendNotificationEmail message, NotificationsDbContext db, IEmailSender emailSender,
        ILogger<SendNotificationEmailHandler> logger, CancellationToken token)
    {
        // Tracked on purpose: EmailSentAt is set below and Wolverine's transaction saves it after Handle returns.
        var notification = await db.Notifications.SingleOrDefaultAsync(n => n.Id == message.NotificationId, token);
        if (notification is null)
        {
            logger.LogWarning("Email for notification {NotificationId} skipped: notification not found",
                message.NotificationId);
            return;
        }

        // A retry or a redelivery after a crash: the email already went out, don't send it again.
        if (notification.EmailSentAt is not null)
        {
            logger.LogInformation("Email for notification {NotificationId} skipped: already sent at {EmailSentAt:u}",
                notification.Id, notification.EmailSentAt);
            return;
        }

        // The view only contains active users; a deactivated user or one without an address gets
        // the in-app notification only. Expected, so it is logged and not retried.
        var email = await db.UserContacts
            .Where(c => c.UserId == notification.UserId)
            .Select(c => c.Email)
            .SingleOrDefaultAsync(token);
        if (string.IsNullOrWhiteSpace(email))
        {
            logger.LogInformation(
                "Email for notification {NotificationId} skipped: user {UserId} is inactive or has no email address",
                notification.Id, notification.UserId);
            return;
        }

        // Send first, then record it. If the commit of EmailSentAt fails after a successful send,
        // the message is retried and the user gets the email twice: at-least-once, accepted,
        // because the other order (record, then send) can lose the email instead.
        await emailSender.SendAsync(email, NotificationText.EmailSubject(notification.Type), notification.Message, token);
        notification.EmailSentAt = DateTime.UtcNow;

        // The address is personal data: log the notification and user ids, not the address.
        logger.LogInformation("Email for notification {NotificationId} sent to user {UserId}",
            notification.Id, notification.UserId);
    }
}
