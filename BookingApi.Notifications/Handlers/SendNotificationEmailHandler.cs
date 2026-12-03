using BookingApi.Notifications.Messages;

namespace BookingApi.Notifications.Handlers;

public class SendNotificationEmailHandler
{
    public void Handle(SendNotificationEmail message, ILogger<SendNotificationEmailHandler> logger)
    {
        logger.LogInformation("Would email notification {NotificationId}", message.NotificationId);
    }
}