using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryPromotedHandler
{
    public async Task Handle(WaitlistEntryPromoted message, Envelope envelope,
        NotificationsDbContext db, ILogger<WaitlistEntryPromotedHandler> logger,
        CancellationToken token)
    {
        var notificationMessage = NotificationText.WaitlistEntryPromoted(message);
        var messageId = envelope.Id;

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                              INSERT INTO notifications.notifications (user_id, message_id, type, message, created_at)
                              VALUES ({message.UserId}, {messageId}, {nameof(NotificationType.WaitlistEntryPromoted)}, {notificationMessage}, {message.OccurredAt})
                              ON CONFLICT (message_id) DO NOTHING
                              """, token);

        logger.LogInformation(
            "WaitlistEntryPromoted: entry {WaitlistEntryId} of user {UserId} became booking {BookingId} " +
            "on {ResourceName} ({ResourceId}), {StartTime:u} to {EndTime:u}, promoted at {OccurredAt:u}; " +
            "message {MessageId}, notification {Outcome}",
            message.WaitlistEntryId, message.UserId, message.BookingId, message.ResourceName, message.ResourceId,
            message.StartTime, message.EndTime, message.OccurredAt,
            messageId, inserted == 1 ? "created" : "skipped (duplicate)");
    }
}