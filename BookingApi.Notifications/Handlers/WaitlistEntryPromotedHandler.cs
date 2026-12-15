using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using BookingApi.Notifications.Messages;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryPromotedHandler
{
    public async Task<OutgoingMessages> Handle(WaitlistEntryPromoted message, Envelope envelope,
        NotificationsDbContext db, ILogger<WaitlistEntryPromotedHandler> logger,
        CancellationToken token)
    {
        var notificationMessage = NotificationText.WaitlistEntryPromoted(message);
        var messageId = envelope.Id;

        var insertedIds = await db.Database.SqlQuery<int>($"""
                              INSERT INTO notifications.notifications (user_id, message_id, type, message, created_at)
                              VALUES ({message.UserId}, {messageId}, {nameof(NotificationType.WaitlistEntryPromoted)}, {notificationMessage}, {message.OccurredAt})
                              ON CONFLICT (message_id) DO NOTHING
                              RETURNING id AS "Value"
                              """).ToListAsync(token);
        // No row back = ON CONFLICT skipped it: a redelivered message, so no second email either.
        int? notificationId = insertedIds.Count == 1 ? insertedIds[0] : null;

        logger.LogInformation(
            "WaitlistEntryPromoted: entry {WaitlistEntryId} of user {UserId} became booking {BookingId} " +
            "on {ResourceName} ({ResourceId}), {StartTime:u} to {EndTime:u}, promoted at {OccurredAt:u}; " +
            "message {MessageId}, notification {Outcome}",
            message.WaitlistEntryId, message.UserId, message.BookingId, message.ResourceName, message.ResourceId,
            message.StartTime, message.EndTime, message.OccurredAt,
            messageId, notificationId is null ? "skipped (duplicate)" : $"{notificationId} created");

        // Duplicate delivery (ON CONFLICT skipped the insert): no email and no push.
        if (notificationId is null) return [];

        // Cascaded in this handler's transaction: the email goes to the durable local queue, NotificationCreated to
        // RabbitMQ for the API's SignalR push. Both are sent only after the commit.
        return [new SendNotificationEmail(notificationId.Value), new NotificationCreated(message.UserId, notificationId.Value)];
    }
}