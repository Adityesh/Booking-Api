using System.Net.Sockets;
using BookingApi.Data;
using BookingApi.Notifications.Data;
using BookingApi.Notifications.Email;
using BookingApi.Notifications.Formatting;
using BookingApi.Notifications.Handlers;
using BookingApi.Notifications.Messages;
using BookingApi.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace BookingApi.Tests.Notifications;

// Real Postgres (shared container): the handler reads the address through the notifications.user_contacts VIEW over
// public.users, which only exists in a real database. SMTP is replaced by RecordingEmailSender.
//
// The handler is called directly, without Wolverine. HandleAsync mimics what Wolverine's transaction middleware does
// around it: one DbContext per message, SaveChangesAsync only when Handle returns normally, nothing saved when it
// throws. The retry/dead-letter policy in Configure(HandlerChain) is Wolverine configuration and is NOT covered here
// (it was checked by hand: Mailpit stopped -> retries -> dead letter -> replay).
//
// Isolation: every test seeds its own user (unique username/email) and its own notification row, and only reads those.
[Collection("Postgres")]
public class SendNotificationEmailHandlerTests(PostgresFixture fixture)
{
    // ---------- fake SMTP ----------

    private sealed class RecordingEmailSender : IEmailSender
    {
        public List<(string To, string Subject, string Body)> Sent { get; } = [];
        public Exception? FailWith { get; init; }

        public Task SendAsync(string to, string subject, string body, CancellationToken token)
        {
            if (FailWith is not null) throw FailWith;
            Sent.Add((to, subject, body));
            return Task.CompletedTask;
        }
    }

    // ---------- helpers ----------

    private AppDbContext CreateAppContext() => new(new DbContextOptionsBuilder<AppDbContext>()
        .UseNpgsql(fixture.ConnectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private NotificationsDbContext CreateNotificationsContext() => new(new DbContextOptionsBuilder<NotificationsDbContext>()
        .UseNpgsql(fixture.ConnectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private async Task<(int UserId, string? Email)> SeedUserAsync(bool hasEmail = true, bool isActive = true)
    {
        var unique = Guid.NewGuid().ToString("N");
        var user = new UserEntity
        {
            Username = $"mail_{unique}",
            PasswordHash = "not-used",
            Role = UserRole.User,
            IsActive = isActive,
            Email = hasEmail ? $"{unique}@example.test" : null
        };

        await using var db = CreateAppContext();
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return (user.Id, user.Email);
    }

    private async Task<NotificationEntity> SeedNotificationAsync(int userId,
        NotificationType type = NotificationType.BookingCancelledByAdmin, DateTime? emailSentAt = null)
    {
        var notification = new NotificationEntity
        {
            UserId = userId,
            MessageId = Guid.NewGuid(),
            Type = type,
            Message = $"Stored notification text {Guid.NewGuid():N}",
            CreatedAt = new DateTime(2026, 12, 8, 10, 0, 0, DateTimeKind.Utc),
            EmailSentAt = emailSentAt
        };

        await using var db = CreateNotificationsContext();
        db.Notifications.Add(notification);
        await db.SaveChangesAsync();
        return notification;
    }

    // What Wolverine does around the handler: SaveChanges only after a normal return.
    private async Task HandleAsync(int notificationId, IEmailSender sender)
    {
        await using var db = CreateNotificationsContext();
        await new SendNotificationEmailHandler().Handle(new SendNotificationEmail(notificationId), db, sender,
            NullLogger<SendNotificationEmailHandler>.Instance, CancellationToken.None);
        await db.SaveChangesAsync();
    }

    private async Task<DateTime?> EmailSentAtAsync(int notificationId)
    {
        await using var db = CreateNotificationsContext();
        return await db.Notifications.AsNoTracking()
            .Where(n => n.Id == notificationId)
            .Select(n => n.EmailSentAt)
            .SingleAsync();
    }

    // ---------- the normal case ----------

    [Fact]
    public async Task ActiveUserWithEmail_SendsStoredTextToTheirAddress_AndRecordsEmailSentAt()
    {
        var (userId, email) = await SeedUserAsync();
        var notification = await SeedNotificationAsync(userId, NotificationType.WaitlistEntryPromoted);
        var sender = new RecordingEmailSender();
        var before = DateTime.UtcNow;

        await HandleAsync(notification.Id, sender);

        var sent = Assert.Single(sender.Sent);
        Assert.Equal(email, sent.To);
        Assert.Equal(NotificationText.EmailSubject(NotificationType.WaitlistEntryPromoted), sent.Subject);
        Assert.Equal(notification.Message, sent.Body); // the same sentence as the in-app inbox

        var emailSentAt = await EmailSentAtAsync(notification.Id);
        Assert.NotNull(emailSentAt);
        // Postgres keeps microseconds, DateTime has 100 ns ticks: allow 1 ms on the lower bound.
        Assert.InRange(emailSentAt.Value, before.AddMilliseconds(-1), DateTime.UtcNow);
    }

    // ---------- idempotency: a redelivery or retry after success sends nothing ----------

    [Fact]
    public async Task SameMessageTwice_SendsOnce_AndKeepsTheFirstTimestamp()
    {
        var (userId, _) = await SeedUserAsync();
        var notification = await SeedNotificationAsync(userId);
        var sender = new RecordingEmailSender();

        await HandleAsync(notification.Id, sender);
        var firstSentAt = await EmailSentAtAsync(notification.Id);
        await HandleAsync(notification.Id, sender); // redelivery after a crash / replayed dead letter

        Assert.Single(sender.Sent);
        Assert.Equal(firstSentAt, await EmailSentAtAsync(notification.Id));
    }

    [Fact]
    public async Task AlreadySentNotification_IsNotSentAgain()
    {
        var (userId, _) = await SeedUserAsync();
        var sentAt = new DateTime(2026, 12, 8, 10, 0, 5, DateTimeKind.Utc);
        var notification = await SeedNotificationAsync(userId, emailSentAt: sentAt);
        var sender = new RecordingEmailSender();

        await HandleAsync(notification.Id, sender);

        Assert.Empty(sender.Sent);
        Assert.Equal(sentAt, await EmailSentAtAsync(notification.Id));
    }

    // ---------- expected skips: no exception, so Wolverine does not retry or dead-letter ----------

    [Fact]
    public async Task UserWithoutEmail_IsSkipped_WithoutError()
    {
        var (userId, _) = await SeedUserAsync(hasEmail: false);
        var notification = await SeedNotificationAsync(userId);
        var sender = new RecordingEmailSender();

        await HandleAsync(notification.Id, sender); // must not throw

        Assert.Empty(sender.Sent);
        Assert.Null(await EmailSentAtAsync(notification.Id));
    }

    [Fact]
    public async Task InactiveUser_IsSkipped_EvenWithAnEmailAddress()
    {
        // The view only contains active users: a deactivated user keeps the in-app notification, gets no email.
        var (userId, _) = await SeedUserAsync(isActive: false);
        var notification = await SeedNotificationAsync(userId);
        var sender = new RecordingEmailSender();

        await HandleAsync(notification.Id, sender);

        Assert.Empty(sender.Sent);
        Assert.Null(await EmailSentAtAsync(notification.Id));
    }

    [Fact]
    public async Task UnknownNotificationId_IsSkipped_WithoutError()
    {
        var sender = new RecordingEmailSender();

        await HandleAsync(notificationId: -1, sender); // ids are identity values, never negative

        Assert.Empty(sender.Sent);
    }

    // ---------- send failures: the exception must reach Wolverine, and nothing is recorded ----------

    [Fact]
    public async Task SendFails_ExceptionPropagates_AndEmailSentAtIsNotSet()
    {
        var (userId, _) = await SeedUserAsync();
        var notification = await SeedNotificationAsync(userId);
        var failing = new RecordingEmailSender { FailWith = new SocketException((int)SocketError.ConnectionRefused) };

        await using var db = CreateNotificationsContext();
        await Assert.ThrowsAsync<SocketException>(() => new SendNotificationEmailHandler().Handle(
            new SendNotificationEmail(notification.Id), db, failing,
            NullLogger<SendNotificationEmailHandler>.Instance, CancellationToken.None));

        // Send first, record after: the failed attempt must not have marked the entity, even before any save.
        // (Recording first would make every retry skip the email -> a lost email.)
        var tracked = db.ChangeTracker.Entries<NotificationEntity>().Single(e => e.Entity.Id == notification.Id);
        Assert.Null(tracked.Entity.EmailSentAt);
        Assert.Null(await EmailSentAtAsync(notification.Id));
    }

    [Fact]
    public async Task RetryAfterAFailedSend_SendsTheEmail()
    {
        var (userId, email) = await SeedUserAsync();
        var notification = await SeedNotificationAsync(userId);
        var failing = new RecordingEmailSender { FailWith = new SocketException((int)SocketError.ConnectionRefused) };
        var working = new RecordingEmailSender();

        await Assert.ThrowsAsync<SocketException>(() => HandleAsync(notification.Id, failing)); // SMTP down
        await HandleAsync(notification.Id, working);                                            // retry / replay

        Assert.Equal(email, Assert.Single(working.Sent).To);
        Assert.NotNull(await EmailSentAtAsync(notification.Id));
    }
}
