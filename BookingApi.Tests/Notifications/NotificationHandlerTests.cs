using BookingApi.Contracts.Events;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Formatting;
using BookingApi.Notifications.Handlers;
using BookingApi.Notifications.Messages;
using BookingApi.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Wolverine;

namespace BookingApi.Tests.Notifications;

// Real Postgres (shared container): ON CONFLICT and the unique index on message_id only exist in a real database.
// Handlers are called directly, without Wolverine, so these tests cover the handler code (who is notified, what is
// stored, what is sent on, and that a redelivered envelope does neither again), not the transport or the transaction
// middleware.
// notifications.user_id has no FK, so each test uses its own fake user id (900_000_000+) and its own envelope ids,
// and only ever reads rows it wrote.
[Collection("Postgres")]
public class NotificationHandlerTests(PostgresFixture fixture)
{
    private static int _userCounter;
    private static int NextUserId() => 900_000_000 + Interlocked.Increment(ref _userCounter);

    // Whole seconds: Postgres stores microseconds, a DateTime has 100 ns ticks.
    private static readonly DateTime OccurredAt = new(2026, 11, 30, 10, 15, 0, DateTimeKind.Utc);
    private static readonly DateTime Start = new(2026, 12, 1, 20, 30, 0, DateTimeKind.Utc);
    private static readonly DateTime End = new(2026, 12, 1, 21, 30, 0, DateTimeKind.Utc);

    // ---------- helpers ----------

    private NotificationsDbContext CreateContext() => new(new DbContextOptionsBuilder<NotificationsDbContext>()
        .UseNpgsql(fixture.ConnectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private static Envelope NewEnvelope() => new() { Id = Guid.NewGuid() };

    private static BookingCancelledByAdmin Cancelled(int userId) => new(
        UserId: userId, BookingId: 3, ResourceId: 1, ResourceName: "Room A",
        StartTime: Start, EndTime: End, OccurredAt: OccurredAt);

    private static WaitlistEntryExpired Expired(int userId) => new(
        UserId: userId, WaitlistEntryId: 11, ResourceId: 1, ResourceName: "Room A",
        RequestedStartTime: Start, RequestedEndTime: End, OccurredAt: OccurredAt);

    private static WaitlistEntryPromoted Promoted(int userId) => new(
        UserId: userId, WaitlistEntryId: 11, BookingId: 42, ResourceId: 1, ResourceName: "Room A",
        StartTime: Start, EndTime: End, OccurredAt: OccurredAt);

    private async Task<OutgoingMessages> HandleAsync(BookingCancelledByAdmin message, Envelope envelope)
    {
        await using var db = CreateContext();
        return await new BookingCancelledByAdminHandler().Handle(message, envelope, db,
            NullLogger<BookingCancelledByAdminHandler>.Instance, CancellationToken.None);
    }

    private async Task<OutgoingMessages> HandleAsync(WaitlistEntryExpired message, Envelope envelope)
    {
        await using var db = CreateContext();
        return await new WaitlistEntryExpiredHandler().Handle(message, envelope, db,
            NullLogger<WaitlistEntryExpiredHandler>.Instance, CancellationToken.None);
    }

    private async Task<OutgoingMessages> HandleAsync(WaitlistEntryPromoted message, Envelope envelope)
    {
        await using var db = CreateContext();
        return await new WaitlistEntryPromotedHandler().Handle(message, envelope, db,
            NullLogger<WaitlistEntryPromotedHandler>.Instance, CancellationToken.None);
    }

    private async Task<List<NotificationEntity>> NotificationsForUserAsync(int userId)
    {
        await using var db = CreateContext();
        return await db.Notifications.AsNoTracking().Where(n => n.UserId == userId).OrderBy(n => n.Id).ToListAsync();
    }

    private static void AssertStored(NotificationEntity row, int userId, Guid messageId, NotificationType type, string text)
    {
        Assert.Equal(userId, row.UserId);
        Assert.Equal(messageId, row.MessageId);
        Assert.Equal(type, row.Type);
        Assert.Equal(text, row.Message);
        Assert.Equal(OccurredAt, row.CreatedAt); // the event's time, not the time it was handled
        Assert.Null(row.ReadAt);                 // new notifications are unread
    }

    private static void AssertEmailAndPush(OutgoingMessages sent, int userId, int notificationId)
    {
        Assert.Equal(2, sent.Count);
        Assert.Equal(new SendNotificationEmail(notificationId), Assert.Single(sent.OfType<SendNotificationEmail>()));
        Assert.Equal(new NotificationCreated(userId, notificationId), Assert.Single(sent.OfType<NotificationCreated>()));
    }

    // ---------- one notification per event, for the affected user ----------

    [Fact]
    public async Task BookingCancelledByAdmin_StoresUnreadNotificationForTheBookingOwner()
    {
        var userId = NextUserId();
        var message = Cancelled(userId);
        var envelope = NewEnvelope();

        await HandleAsync(message, envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertStored(row, userId, envelope.Id, NotificationType.BookingCancelledByAdmin,
            NotificationText.BookingCancelledByAdmin(message));
    }

    [Fact]
    public async Task WaitlistEntryExpired_StoresUnreadNotificationForTheWaitingUser()
    {
        var userId = NextUserId();
        var message = Expired(userId);
        var envelope = NewEnvelope();

        await HandleAsync(message, envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertStored(row, userId, envelope.Id, NotificationType.WaitlistEntryExpired,
            NotificationText.WaitlistEntryExpired(message));
    }

    [Fact]
    public async Task WaitlistEntryPromoted_StoresUnreadNotificationForThePromotedUser()
    {
        var userId = NextUserId();
        var message = Promoted(userId);
        var envelope = NewEnvelope();

        await HandleAsync(message, envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertStored(row, userId, envelope.Id, NotificationType.WaitlistEntryPromoted,
            NotificationText.WaitlistEntryPromoted(message));
    }

    // ---------- idempotency: a redelivered envelope stores nothing new ----------
    // One test per handler on purpose: each handler has its own copy of the INSERT, so each needs its own proof.

    [Fact]
    public async Task BookingCancelledByAdmin_SameEnvelopeTwice_StoresOneNotification()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        await HandleAsync(Cancelled(userId), envelope);
        await HandleAsync(Cancelled(userId), envelope); // redelivery: same envelope id, no exception

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        Assert.Equal(envelope.Id, row.MessageId);
    }

    [Fact]
    public async Task WaitlistEntryExpired_SameEnvelopeTwice_StoresOneNotification()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        await HandleAsync(Expired(userId), envelope);
        await HandleAsync(Expired(userId), envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        Assert.Equal(envelope.Id, row.MessageId);
    }

    [Fact]
    public async Task WaitlistEntryPromoted_SameEnvelopeTwice_StoresOneNotification()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        await HandleAsync(Promoted(userId), envelope);
        await HandleAsync(Promoted(userId), envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        Assert.Equal(envelope.Id, row.MessageId);
    }

    // Control for the tests above: the guard is per message, not per user or per event content.
    [Fact]
    public async Task IdenticalEventsInDifferentEnvelopes_StoreOneNotificationEach()
    {
        var userId = NextUserId();
        var first = NewEnvelope();
        var second = NewEnvelope();

        await HandleAsync(Cancelled(userId), first);
        await HandleAsync(Cancelled(userId), second);

        var rows = await NotificationsForUserAsync(userId);
        Assert.Equal([first.Id, second.Id], rows.Select(r => r.MessageId));
    }

    // ---------- what is sent on: one email and one push per stored notification ----------
    // The second half of each test is the redelivery: a duplicate must not email or push again.

    [Fact]
    public async Task BookingCancelledByAdmin_SendsOneEmailAndOnePush_AndNothingForADuplicate()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        var sent = await HandleAsync(Cancelled(userId), envelope);
        var sentForDuplicate = await HandleAsync(Cancelled(userId), envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertEmailAndPush(sent, userId, row.Id);
        Assert.Empty(sentForDuplicate);
    }

    [Fact]
    public async Task WaitlistEntryExpired_SendsOneEmailAndOnePush_AndNothingForADuplicate()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        var sent = await HandleAsync(Expired(userId), envelope);
        var sentForDuplicate = await HandleAsync(Expired(userId), envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertEmailAndPush(sent, userId, row.Id);
        Assert.Empty(sentForDuplicate);
    }

    [Fact]
    public async Task WaitlistEntryPromoted_SendsOneEmailAndOnePush_AndNothingForADuplicate()
    {
        var userId = NextUserId();
        var envelope = NewEnvelope();

        var sent = await HandleAsync(Promoted(userId), envelope);
        var sentForDuplicate = await HandleAsync(Promoted(userId), envelope);

        var row = Assert.Single(await NotificationsForUserAsync(userId));
        AssertEmailAndPush(sent, userId, row.Id);
        Assert.Empty(sentForDuplicate);
    }
}
