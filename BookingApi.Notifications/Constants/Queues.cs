using BookingApi.Contracts.Constants;

namespace BookingApi.Notifications.Constants;

public static class Queues
{
    private const string Prefix = "notifications";
    public const string BookingCancelledByAdmin = $"{Prefix}.{Exchanges.BookingCancelledByAdmin}";
    public const string WaitlistEntryExpired = $"{Prefix}.{Exchanges.WaitlistEntryExpired}";
    public const string WaitlistEntryPromoted = $"{Prefix}.{Exchanges.WaitlistEntryPromoted}";
}