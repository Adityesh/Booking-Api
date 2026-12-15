using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using BookingApi.Notifications.Messages;
using Microsoft.EntityFrameworkCore;
using Wolverine;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryExpiredHandler
{
    public async Task<OutgoingMessages> Handle(WaitlistEntryExpired message, Envelope envelope,
        NotificationsDbContext db, ILogger<WaitlistEntryExpiredHandler> logger,
        CancellationToken token)
    {
        var notificationMessage = NotificationText.WaitlistEntryExpired(message);
        var messageId = envelope.Id;

        var insertedIds = await db.Database.SqlQuery<int>($"""
                                  INSERT INTO notifications.notifications (user_id, message_id, type, message, created_at)
                                  VALUES ({message.UserId}, {messageId}, {nameof(NotificationType.WaitlistEntryExpired)}, {notificationMessage}, {message.OccurredAt})
                                  ON CONFLICT (message_id) DO NOTHING
                                  RETURNING id AS "Value"
                                  """).ToListAsync(token);
        // No row back = ON CONFLICT skipped it: a redelivered message, so no second email either.
        int? notificationId = insertedIds.Count == 1 ? insertedIds[0] : null;

        logger.LogInformation(
            "WaitlistEntryExpired: entry {WaitlistEntryId} of user {UserId} on {ResourceName} ({ResourceId}), " +
            "requested {RequestedStartTime:u} to {RequestedEndTime:u}, expired at {OccurredAt:u}; " +
            "message {MessageId}, notification {Outcome}",
            message.WaitlistEntryId, message.UserId, message.ResourceName, message.ResourceId,
            message.RequestedStartTime, message.RequestedEndTime, message.OccurredAt,
            messageId, notificationId is null ? "skipped (duplicate)" : $"{notificationId} created");

        // Duplicate delivery (ON CONFLICT skipped the insert): no email and no push.
        if (notificationId is null) return [];

        // Cascaded in this handler's transaction: the email goes to the durable local queue, NotificationCreated to
        // RabbitMQ for the API's SignalR push. Both are sent only after the commit.
        return [new SendNotificationEmail(notificationId.Value), new NotificationCreated(message.UserId, notificationId.Value)];
    }
}