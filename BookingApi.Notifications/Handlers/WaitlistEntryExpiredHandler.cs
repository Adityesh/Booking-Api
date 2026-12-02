using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryExpiredHandler
{
    public async Task Handle(WaitlistEntryExpired message, Envelope envelope,
        NotificationsDbContext db, ILogger<WaitlistEntryExpiredHandler> logger,
        CancellationToken token)
    {
        var notificationMessage = NotificationText.WaitlistEntryExpired(message);
        var messageId = envelope.Id;

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                                  INSERT INTO notifications.notifications (user_id, message_id, type, message, created_at)
                                  VALUES ({message.UserId}, {messageId}, {nameof(NotificationType.WaitlistEntryExpired)}, {notificationMessage}, {message.OccurredAt})
                                  ON CONFLICT (message_id) DO NOTHING
                                  """, token);

        logger.LogInformation(
            "WaitlistEntryExpired: entry {WaitlistEntryId} of user {UserId} on {ResourceName} ({ResourceId}), " +
            "requested {RequestedStartTime:u} to {RequestedEndTime:u}, expired at {OccurredAt:u}; " +
            "message {MessageId}, notification {Outcome}",
            message.WaitlistEntryId, message.UserId, message.ResourceName, message.ResourceId,
            message.RequestedStartTime, message.RequestedEndTime, message.OccurredAt,
            messageId, inserted == 1 ? "created" : "skipped (duplicate)");
    }
}