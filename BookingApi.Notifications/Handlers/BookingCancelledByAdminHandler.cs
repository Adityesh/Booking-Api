using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace BookingApi.Notifications.Handlers;

public class BookingCancelledByAdminHandler
{
    public async Task Handle(BookingCancelledByAdmin message, Envelope envelope,
        NotificationsDbContext db, ILogger<BookingCancelledByAdminHandler> logger,
        CancellationToken token)
    {
        var notificationMessage = NotificationText.BookingCancelledByAdmin(message);
        var messageId = envelope.Id;

        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
                                  INSERT INTO notifications.notifications (user_id, message_id, type, message, created_at)
                                  VALUES ({message.UserId}, {messageId}, {nameof(NotificationType.BookingCancelledByAdmin)}, {notificationMessage}, {message.OccurredAt})
                                  ON CONFLICT (message_id) DO NOTHING
                                  """, token);

        logger.LogInformation(
            "BookingCancelledByAdmin: booking {BookingId} of user {UserId} on {ResourceName} ({ResourceId}), " +
            "{StartTime:u} to {EndTime:u}, cancelled at {OccurredAt:u}; message {MessageId}, notification {Outcome}",
            message.BookingId, message.UserId, message.ResourceName, message.ResourceId,
            message.StartTime, message.EndTime, message.OccurredAt,
            messageId, inserted == 1 ? "created" : "skipped (duplicate)");
    }
}