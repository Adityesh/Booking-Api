using BookingApi.Contracts.Events;

namespace BookingApi.Notifications.Handlers;

public class WaitlistEntryExpiredHandler
{
    public void Handle(WaitlistEntryExpired message, ILogger<WaitlistEntryExpiredHandler> logger)
    {
        logger.LogInformation(
            "WaitlistEntryExpired: entry {WaitlistEntryId} of user {UserId} on {ResourceName} ({ResourceId}), " +
            "requested {RequestedStartTime:u} to {RequestedEndTime:u}, expired at {OccurredAt:u}",
            message.WaitlistEntryId, message.UserId, message.ResourceName, message.ResourceId,
            message.RequestedStartTime, message.RequestedEndTime, message.OccurredAt);
    }
}