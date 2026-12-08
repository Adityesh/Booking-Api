using System.Globalization;
using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;

namespace BookingApi.Notifications.Formatting;

// The sentence stored in notifications.message (varchar(500)) and reused for email.
// Times are rendered once, in UTC, with an explicit "UTC" label: a stored sentence cannot be converted to the
// reader's time zone later. Invariant culture, so the text does not depend on the machine's locale.
public static class NotificationText
{
    private const string DateFormat = "d MMM yyyy";
    private const string TimeFormat = "HH:mm";

    public static string BookingCancelledByAdmin(BookingCancelledByAdmin message) =>
        $"Your booking of {message.ResourceName} on {FormatRange(message.StartTime, message.EndTime)} " +
        "was cancelled by an administrator.";

    public static string WaitlistEntryExpired(WaitlistEntryExpired message) =>
        $"Your waitlist request for {message.ResourceName} on " +
        $"{FormatRange(message.RequestedStartTime, message.RequestedEndTime)} expired: " +
        "no place became free before it started.";

    public static string WaitlistEntryPromoted(WaitlistEntryPromoted message) =>
        $"A place became free on {message.ResourceName}: your waitlist request for " +
        $"{FormatRange(message.StartTime, message.EndTime)} is now confirmed as booking #{message.BookingId}.";

    // The email body is the stored sentence; only the subject is chosen here, from the stored type.
    public static string EmailSubject(NotificationType type) => type switch
    {
        NotificationType.BookingCancelledByAdmin => "Your booking was cancelled",
        NotificationType.WaitlistEntryExpired => "Your waitlist request expired",
        NotificationType.WaitlistEntryPromoted => "Your waitlist request is now a booking",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No email subject for this notification type")
    };

    // "1 Dec 2026, 20:30–21:30 UTC", or with both dates when the range crosses midnight:
    // "1 Dec 2026, 23:00 – 2 Dec 2026, 01:00 UTC".
    private static string FormatRange(DateTime start, DateTime end)
    {
        var startDate = start.ToString(DateFormat, CultureInfo.InvariantCulture);
        var startTime = start.ToString(TimeFormat, CultureInfo.InvariantCulture);
        var endTime = end.ToString(TimeFormat, CultureInfo.InvariantCulture);

        if (start.Date == end.Date)
            return $"{startDate}, {startTime}–{endTime} UTC";

        var endDate = end.ToString(DateFormat, CultureInfo.InvariantCulture);
        return $"{startDate}, {startTime} – {endDate}, {endTime} UTC";
    }
}
