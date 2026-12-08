using System.Globalization;
using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;

namespace BookingApi.Tests.Notifications;

// Pure formatting: the exact sentence stored in notifications.message, the midnight-crossing range, and that the
// machine's culture never leaks into the text (the worker may run under any locale, e.g. en-IN here, a container elsewhere).
public class NotificationTextTests
{
    private static DateTime Utc(int year, int month, int day, int hour, int minute) =>
        new(year, month, day, hour, minute, 0, DateTimeKind.Utc);

    private static BookingCancelledByAdmin Cancelled(DateTime start, DateTime end) => new(
        UserId: 7, BookingId: 3, ResourceId: 1, ResourceName: "Room A",
        StartTime: start, EndTime: end, OccurredAt: Utc(2026, 11, 30, 10, 0));

    [Fact]
    public void BookingCancelledByAdmin_SameDay_RendersDateOnceWithTimeRange()
    {
        var text = NotificationText.BookingCancelledByAdmin(Cancelled(Utc(2026, 12, 1, 20, 30), Utc(2026, 12, 1, 21, 30)));

        Assert.Equal("Your booking of Room A on 1 Dec 2026, 20:30–21:30 UTC was cancelled by an administrator.", text);
    }

    [Fact]
    public void WaitlistEntryExpired_RendersRequestedRange()
    {
        var message = new WaitlistEntryExpired(
            UserId: 7, WaitlistEntryId: 11, ResourceId: 1, ResourceName: "Room A",
            RequestedStartTime: Utc(2026, 12, 1, 9, 5), RequestedEndTime: Utc(2026, 12, 1, 10, 0),
            OccurredAt: Utc(2026, 12, 1, 9, 5));

        var text = NotificationText.WaitlistEntryExpired(message);

        Assert.Equal(
            "Your waitlist request for Room A on 1 Dec 2026, 09:05–10:00 UTC expired: no place became free before it started.",
            text);
    }

    [Fact]
    public void WaitlistEntryPromoted_IncludesTheNewBookingId()
    {
        var message = new WaitlistEntryPromoted(
            UserId: 7, WaitlistEntryId: 11, BookingId: 42, ResourceId: 1, ResourceName: "Room A",
            StartTime: Utc(2026, 12, 1, 20, 30), EndTime: Utc(2026, 12, 1, 21, 30),
            OccurredAt: Utc(2026, 11, 30, 10, 0));

        var text = NotificationText.WaitlistEntryPromoted(message);

        Assert.Equal(
            "A place became free on Room A: your waitlist request for 1 Dec 2026, 20:30–21:30 UTC is now confirmed as booking #42.",
            text);
    }

    [Fact]
    public void RangeCrossingMidnight_RendersBothDates()
    {
        // Also crosses a year boundary: "23:00–01:00" alone would read as ending before it starts.
        var text = NotificationText.BookingCancelledByAdmin(Cancelled(Utc(2026, 12, 31, 23, 0), Utc(2027, 1, 1, 1, 0)));

        Assert.Equal(
            "Your booking of Room A on 31 Dec 2026, 23:00 – 1 Jan 2027, 01:00 UTC was cancelled by an administrator.",
            text);
    }

    [Theory]
    [InlineData("de-DE")] // would give "Dez." and "." separators
    [InlineData("hi-IN")] // the developer machine's family of cultures
    [InlineData("ar-SA")] // Hijri calendar: a leaked culture would even change the year
    public void Text_DoesNotDependOnTheCurrentCulture(string cultureName)
    {
        var message = Cancelled(Utc(2026, 12, 1, 20, 30), Utc(2026, 12, 1, 21, 30));
        var expected = NotificationText.BookingCancelledByAdmin(message); // under the runner's culture

        var original = CultureInfo.CurrentCulture;
        var originalUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = new CultureInfo(cultureName);

            Assert.Equal(expected, NotificationText.BookingCancelledByAdmin(message));
            Assert.Contains("1 Dec 2026, 20:30–21:30 UTC", NotificationText.BookingCancelledByAdmin(message));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            CultureInfo.CurrentUICulture = originalUi;
        }
    }

    // ---------- email subjects ----------

    [Theory]
    [InlineData(NotificationType.BookingCancelledByAdmin, "Your booking was cancelled")]
    [InlineData(NotificationType.WaitlistEntryExpired, "Your waitlist request expired")]
    [InlineData(NotificationType.WaitlistEntryPromoted, "Your waitlist request is now a booking")]
    public void EmailSubject_HasOneSubjectPerType(NotificationType type, string expected) =>
        Assert.Equal(expected, NotificationText.EmailSubject(type));

    [Fact]
    public void EmailSubject_CoversEveryNotificationType()
    {
        // A new enum member without a subject would only fail at runtime, in the worker, as a dead letter.
        foreach (var type in Enum.GetValues<NotificationType>())
            Assert.False(string.IsNullOrWhiteSpace(NotificationText.EmailSubject(type)));
    }
}
