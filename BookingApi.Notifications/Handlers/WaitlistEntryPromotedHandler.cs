using BookingApi.Contracts.Events;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryPromotedHandler
{
    public void Handle(WaitlistEntryPromoted message, ILogger<WaitlistEntryPromotedHandler> logger)
    {
        logger.LogInformation(
            "WaitlistEntryPromoted: entry {WaitlistEntryId} of user {UserId} became booking {BookingId} " +
            "on {ResourceName} ({ResourceId}), {StartTime:u} to {EndTime:u}, promoted at {OccurredAt:u}",
            message.WaitlistEntryId, message.UserId, message.BookingId, message.ResourceName, message.ResourceId,
            message.StartTime, message.EndTime, message.OccurredAt);
    }
}