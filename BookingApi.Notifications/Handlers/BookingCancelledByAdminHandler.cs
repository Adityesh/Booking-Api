using BookingApi.Contracts.Events;

namespace BookingApi.Notifications.Handlers;

public class BookingCancelledByAdminHandler
{
    public void Handle(BookingCancelledByAdmin message, ILogger<BookingCancelledByAdminHandler> logger)
    {
        logger.LogInformation(
            "BookingCancelledByAdmin: booking {BookingId} of user {UserId} on {ResourceName} ({ResourceId}), " +
            "{StartTime:u} to {EndTime:u}, cancelled at {OccurredAt:u}",
            message.BookingId, message.UserId, message.ResourceName, message.ResourceId,
            message.StartTime, message.EndTime, message.OccurredAt);
    }
}