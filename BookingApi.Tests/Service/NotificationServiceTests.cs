using BookingApi.Dto;
using BookingApi.Dto.Notification;
using BookingApi.Notifications.Data;
using BookingApi.Service;
using BookingApi.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Tests.Service;

// Real Postgres (shared container): ExecuteUpdateAsync and the NULLS ordering of ReadAt only behave like production
// on a real database. notifications.user_id has no FK to users, so each test uses its own fake user ids from a range
// no other test class uses (NotificationHandlerTests uses 900_000_000+), and only reads rows it wrote.
[Collection("Postgres")]
public class NotificationServiceTests(PostgresFixture fixture)
{
    private static int _userCounter;
    private static int NextUserId() => 920_000_000 + Interlocked.Increment(ref _userCounter);

    // Whole seconds: Postgres stores microseconds, a DateTime has 100 ns ticks.
    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    // ---------- helpers ----------

    private NotificationsDbContext CreateContext() => new(new DbContextOptionsBuilder<NotificationsDbContext>()
        .UseNpgsql(fixture.ConnectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private async Task<int> SeedAsync(int userId, DateTime? createdAt = null, DateTime? readAt = null,
        NotificationType type = NotificationType.BookingCancelledByAdmin, string? message = null)
    {
        await using var db = CreateContext();
        var notification = new NotificationEntity
        {
            UserId = userId,
            MessageId = Guid.NewGuid(),
            Type = type,
            Message = message ?? $"text {Guid.NewGuid():N}",
            CreatedAt = createdAt ?? T0,
            ReadAt = readAt
        };
        db.Notifications.Add(notification);
        await db.SaveChangesAsync();
        return notification.Id;
    }

    private async Task<DateTime?> ReadAtAsync(int id)
    {
        await using var db = CreateContext();
        return await db.Notifications.AsNoTracking().Where(n => n.Id == id).Select(n => n.ReadAt).SingleAsync();
    }

    private async Task<T> WithServiceAsync<T>(Func<NotificationService, Task<T>> action)
    {
        await using var db = CreateContext();
        return await action(new NotificationService(db));
    }

    private Task<PagedResult<NotificationResponseDto>> GetAllAsync(int userId, bool unreadOnly = false,
        int page = 1, int pageSize = 20) =>
        WithServiceAsync(s => s.GetAllAsync(
            new GetMyNotificationsDto(UnreadOnly: unreadOnly, Page: page, PageSize: pageSize), userId,
            CancellationToken.None));

    // ======================= GetAllAsync =======================

    [Fact]
    public async Task GetAll_ReturnsOnlyTheCallersNotifications()
    {
        var me = NextUserId();
        var other = NextUserId();
        var mine = await SeedAsync(me);
        await SeedAsync(other);

        var page = await GetAllAsync(me);

        Assert.Equal(1, page.Count);
        Assert.Equal([mine], page.Data.Select(n => n.Id));
    }

    [Fact]
    public async Task GetAll_MapsEveryFieldOfTheRow()
    {
        var me = NextUserId();
        var readAt = T0.AddMinutes(5);
        var id = await SeedAsync(me, createdAt: T0, readAt: readAt, type: NotificationType.WaitlistEntryPromoted,
            message: "A place became free");

        var item = Assert.Single((await GetAllAsync(me)).Data);

        Assert.Equal(new NotificationResponseDto(Id: id, Type: NotificationType.WaitlistEntryPromoted,
            Message: "A place became free", CreatedAt: T0, ReadAt: readAt), item);
    }

    [Fact]
    public async Task GetAll_NewestFirst_AndTiesOnCreatedAtBrokenByIdDescending()
    {
        // One promotion writes two notifications with the same OccurredAt: without the Id tie-breaker their order
        // is undefined and they can swap between pages. Read/unread state must not affect the order.
        var me = NextUserId();
        var oldest = await SeedAsync(me, createdAt: T0);
        var tieFirst = await SeedAsync(me, createdAt: T0.AddHours(1), readAt: T0.AddHours(2));
        var tieSecond = await SeedAsync(me, createdAt: T0.AddHours(1));

        var page = await GetAllAsync(me);

        Assert.Equal([tieSecond, tieFirst, oldest], page.Data.Select(n => n.Id));
    }

    [Fact]
    public async Task GetAll_Pages_AndCountIsTheTotalAcrossAllPages()
    {
        var me = NextUserId();
        var ids = new List<int>();
        for (var i = 0; i < 5; i++) ids.Add(await SeedAsync(me, createdAt: T0.AddMinutes(i)));
        ids.Reverse(); // newest first

        var second = await GetAllAsync(me, page: 2, pageSize: 2);
        var last = await GetAllAsync(me, page: 3, pageSize: 2);
        var beyond = await GetAllAsync(me, page: 4, pageSize: 2);

        Assert.Equal(5, second.Count);
        Assert.Equal(2, second.Page);
        Assert.Equal(2, second.PageSize);
        Assert.Equal(ids.Skip(2).Take(2), second.Data.Select(n => n.Id));
        Assert.Equal([ids[4]], last.Data.Select(n => n.Id));
        Assert.Empty(beyond.Data);
        Assert.Equal(5, beyond.Count);
    }

    [Fact]
    public async Task GetAll_UnreadOnly_FiltersBothTheListAndTheCount()
    {
        var me = NextUserId();
        var unread = await SeedAsync(me, createdAt: T0);
        await SeedAsync(me, createdAt: T0.AddMinutes(1), readAt: T0.AddMinutes(2));

        var all = await GetAllAsync(me);
        var unreadOnly = await GetAllAsync(me, unreadOnly: true);

        Assert.Equal(2, all.Count); // control: the read one exists and is listed without the filter
        Assert.Equal(1, unreadOnly.Count);
        Assert.Equal([unread], unreadOnly.Data.Select(n => n.Id));
    }

    [Fact]
    public async Task GetAll_NoNotifications_ReturnsAnEmptyPage()
    {
        var page = await GetAllAsync(NextUserId());

        Assert.Equal(0, page.Count);
        Assert.Empty(page.Data);
    }

    // ======================= GetCountAsync =======================

    [Fact]
    public async Task UnreadCount_CountsOnlyTheCallersUnreadNotifications()
    {
        var me = NextUserId();
        var other = NextUserId();
        await SeedAsync(me);
        await SeedAsync(me);
        await SeedAsync(me, readAt: T0.AddMinutes(1));
        await SeedAsync(other);

        var result = await WithServiceAsync(s => s.GetCountAsync(me, CancellationToken.None));

        Assert.Equal(new UnreadCountDto(Count: 2), result);
    }

    // ======================= ReadNotificationAsync =======================

    [Fact]
    public async Task Read_OwnUnreadNotification_SetsReadAtToNow()
    {
        var me = NextUserId();
        var id = await SeedAsync(me);
        var before = DateTime.UtcNow;

        var result = await WithServiceAsync(s => s.ReadNotificationAsync(id, me, CancellationToken.None));

        Assert.Equal(ReadNotificationResult.Success, result);
        var readAt = await ReadAtAsync(id);
        Assert.NotNull(readAt);
        Assert.InRange(readAt.Value, before.AddMilliseconds(-1), DateTime.UtcNow); // microsecond rounding
    }

    [Fact]
    public async Task Read_AlreadyRead_IsSuccess_AndKeepsTheFirstReadAt()
    {
        // Idempotent like cancelling a booking: a retry (two tabs, a double click) lands in the same state.
        var me = NextUserId();
        var firstReadAt = T0.AddMinutes(3);
        var id = await SeedAsync(me, readAt: firstReadAt);

        var result = await WithServiceAsync(s => s.ReadNotificationAsync(id, me, CancellationToken.None));

        Assert.Equal(ReadNotificationResult.Success, result);
        Assert.Equal(firstReadAt, await ReadAtAsync(id));
    }

    [Fact]
    public async Task Read_SomeoneElsesNotification_IsNotFound_AndStaysUnread()
    {
        // Not Success: that would tell the caller the id exists (404, not 403/204, for "not yours").
        var owner = NextUserId();
        var intruder = NextUserId();
        var id = await SeedAsync(owner);

        var result = await WithServiceAsync(s => s.ReadNotificationAsync(id, intruder, CancellationToken.None));

        Assert.Equal(ReadNotificationResult.NotFound, result);
        Assert.Null(await ReadAtAsync(id));
    }

    [Fact]
    public async Task Read_SomeoneElsesAlreadyReadNotification_IsNotFound()
    {
        // The zero-rows-updated path: the existence check must also be scoped to the caller.
        var owner = NextUserId();
        var id = await SeedAsync(owner, readAt: T0.AddMinutes(1));

        var result = await WithServiceAsync(s => s.ReadNotificationAsync(id, NextUserId(), CancellationToken.None));

        Assert.Equal(ReadNotificationResult.NotFound, result);
    }

    [Fact]
    public async Task Read_UnknownId_IsNotFound()
    {
        var result = await WithServiceAsync(s => s.ReadNotificationAsync(-1, NextUserId(), CancellationToken.None));

        Assert.Equal(ReadNotificationResult.NotFound, result);
    }

    // ======================= BulkReadNotificationsAsync =======================

    [Fact]
    public async Task ReadAll_MarksTheCallersUnread_KeepsEarlierReadTimes_AndLeavesOtherUsersAlone()
    {
        var me = NextUserId();
        var other = NextUserId();
        var unread1 = await SeedAsync(me);
        var unread2 = await SeedAsync(me);
        var earlierReadAt = T0.AddMinutes(7);
        var alreadyRead = await SeedAsync(me, readAt: earlierReadAt);
        var othersUnread = await SeedAsync(other);

        await WithServiceAsync(async s =>
        {
            await s.BulkReadNotificationsAsync(me, CancellationToken.None);
            return true;
        });

        Assert.NotNull(await ReadAtAsync(unread1));
        Assert.NotNull(await ReadAtAsync(unread2));
        Assert.Equal(earlierReadAt, await ReadAtAsync(alreadyRead));
        Assert.Null(await ReadAtAsync(othersUnread));
    }
}
