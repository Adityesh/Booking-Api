using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingApi.Dto;
using BookingApi.Dto.Notification;
using BookingApi.Notifications.Data;
using BookingApi.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Tests.Integration;

// /api/notification through the real pipeline: the second DbContext wired to the test database, query binding,
// what is (and is not) on the wire, and ownership. 401 for anonymous callers lives in AuthorizationIntegrationTests;
// the query logic in NotificationServiceTests. Notifications are seeded directly (the worker writes them in
// production) for real users who log in through the API.
[Collection("Postgres")]
public class NotificationEndpointTests(PostgresFixture fixture) : ApiTestBase(fixture)
{
    private static readonly DateTime T0 = new(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);

    private NotificationsDbContext CreateNotificationsContext() => new(
        new DbContextOptionsBuilder<NotificationsDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options);

    private async Task<int> SeedNotificationAsync(int userId, DateTime? createdAt = null, DateTime? readAt = null,
        string message = "Your booking of Room A was cancelled by an administrator.")
    {
        await using var db = CreateNotificationsContext();
        var notification = new NotificationEntity
        {
            UserId = userId,
            MessageId = Guid.NewGuid(),
            Type = NotificationType.BookingCancelledByAdmin,
            Message = message,
            CreatedAt = createdAt ?? T0,
            ReadAt = readAt,
            EmailSentAt = T0.AddSeconds(5)
        };
        db.Notifications.Add(notification);
        await db.SaveChangesAsync();
        return notification.Id;
    }

    private async Task<DateTime?> ReadAtAsync(int id)
    {
        await using var db = CreateNotificationsContext();
        return await db.Notifications.AsNoTracking().Where(n => n.Id == id).Select(n => n.ReadAt).SingleAsync();
    }

    // ======================= GET me =======================

    [Fact]
    public async Task Me_ReturnsOnlyTheCallersNotifications_WithTheWireFormat()
    {
        var owner = await CreateUserWithTokenAsync();
        var other = await CreateUserWithTokenAsync();
        var mine = await SeedNotificationAsync(owner.Id);
        await SeedNotificationAsync(other.Id);
        using var client = CreateClient(owner.Token);

        var response = await client.GetAsync($"{Routes.Notification}/me");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = await ReadJsonAsync(response);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(20, doc.RootElement.GetProperty("pageSize").GetInt32()); // record default honoured
        var item = Assert.Single(doc.RootElement.GetProperty("data").EnumerateArray());
        Assert.Equal(mine, item.GetProperty("id").GetInt32());
        Assert.Equal("BookingCancelledByAdmin", item.GetProperty("type").GetString()); // enum as text, not 0
        Assert.Equal(JsonValueKind.Null, item.GetProperty("readAt").ValueKind);

        // Internal columns never leave the API.
        var names = item.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(["id", "type", "message", "createdAt", "readAt"], names);
    }

    [Fact]
    public async Task Me_UnreadOnly_BindsFromTheQueryString()
    {
        var owner = await CreateUserWithTokenAsync();
        var unread = await SeedNotificationAsync(owner.Id, createdAt: T0);
        await SeedNotificationAsync(owner.Id, createdAt: T0.AddMinutes(1), readAt: T0.AddMinutes(2));
        using var client = CreateClient(owner.Token);

        var page = await client.GetFromJsonAsync<PagedResult<NotificationResponseDto>>(
            $"{Routes.Notification}/me?unreadOnly=true", ApiJson);

        Assert.Equal(1, page!.Count);
        Assert.Equal([unread], page.Data.Select(n => n.Id));
    }

    [Theory]
    [InlineData("page=0")]
    [InlineData("pageSize=0")]
    [InlineData("pageSize=101")]
    [InlineData("unreadOnly=maybe")]
    public async Task Me_InvalidQuery_Returns400ProblemDetails(string query)
    {
        var user = await CreateUserWithTokenAsync();
        using var client = CreateClient(user.Token);

        var response = await client.GetAsync($"{Routes.Notification}/me?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    // ======================= GET me/unread-count =======================

    [Fact]
    public async Task UnreadCount_ReturnsACountObject_ForTheCallerOnly()
    {
        var owner = await CreateUserWithTokenAsync();
        var other = await CreateUserWithTokenAsync();
        await SeedNotificationAsync(owner.Id);
        await SeedNotificationAsync(owner.Id, readAt: T0.AddMinutes(1));
        await SeedNotificationAsync(other.Id);
        using var client = CreateClient(owner.Token);

        var response = await client.GetAsync($"{Routes.Notification}/me/unread-count");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("{\"count\":1}", await response.Content.ReadAsStringAsync());
    }

    // ======================= POST {id}/read =======================

    [Fact]
    public async Task Read_OwnNotification_Returns204_AndIsIdempotent()
    {
        var owner = await CreateUserWithTokenAsync();
        var id = await SeedNotificationAsync(owner.Id);
        using var client = CreateClient(owner.Token);

        var first = await client.PostAsync($"{Routes.Notification}/{id}/read", null);
        var readAt = await ReadAtAsync(id);
        var second = await client.PostAsync($"{Routes.Notification}/{id}/read", null);

        Assert.Equal(HttpStatusCode.NoContent, first.StatusCode);
        Assert.NotNull(readAt);
        Assert.Equal(HttpStatusCode.NoContent, second.StatusCode);
        Assert.Equal(readAt, await ReadAtAsync(id)); // the retry did not move the timestamp
    }

    [Fact]
    public async Task Read_SomeoneElsesNotification_Returns404_AndLeavesItUnread()
    {
        var owner = await CreateUserWithTokenAsync();
        var intruder = await CreateUserWithTokenAsync();
        var control = await SeedNotificationAsync(owner.Id);
        var target = await SeedNotificationAsync(owner.Id);
        using var ownerClient = CreateClient(owner.Token);
        using var intruderClient = CreateClient(intruder.Token);

        // Control first: the route works and the owner may mark their own notification.
        var ownerResponse = await ownerClient.PostAsync($"{Routes.Notification}/{control}/read", null);
        var intruderResponse = await intruderClient.PostAsync($"{Routes.Notification}/{target}/read", null);

        Assert.Equal(HttpStatusCode.NoContent, ownerResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, intruderResponse.StatusCode);
        Assert.Null(await ReadAtAsync(target));
    }

    [Fact]
    public async Task Read_UnknownId_Returns404()
    {
        var user = await CreateUserWithTokenAsync();
        using var client = CreateClient(user.Token);

        var response = await client.PostAsync($"{Routes.Notification}/{int.MaxValue}/read", null);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ======================= POST read-all =======================

    [Fact]
    public async Task ReadAll_Returns204_AndMarksOnlyTheCallersNotifications()
    {
        var owner = await CreateUserWithTokenAsync();
        var other = await CreateUserWithTokenAsync();
        var mine1 = await SeedNotificationAsync(owner.Id);
        var mine2 = await SeedNotificationAsync(owner.Id);
        var theirs = await SeedNotificationAsync(other.Id);
        using var client = CreateClient(owner.Token);

        var response = await client.PostAsync($"{Routes.Notification}/read-all", null);
        var count = await client.GetFromJsonAsync<UnreadCountDto>($"{Routes.Notification}/me/unread-count", ApiJson);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.NotNull(await ReadAtAsync(mine1));
        Assert.NotNull(await ReadAtAsync(mine2));
        Assert.Null(await ReadAtAsync(theirs));
        Assert.Equal(0, count!.Count);
    }

    [Fact]
    public async Task ReadAll_WithNothingUnread_StillReturns204()
    {
        var user = await CreateUserWithTokenAsync();
        using var client = CreateClient(user.Token);

        var response = await client.PostAsync($"{Routes.Notification}/read-all", null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }
}
