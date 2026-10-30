using BookingApi.Contracts.Events;
using BookingApi.Data;
using BookingApi.Dto.Booking;
using BookingApi.Dto.Waitlist;
using BookingApi.Service;
using BookingApi.Tests.Fixtures;
using Microsoft.EntityFrameworkCore;
using BookingApi.Tests.Helpers;

namespace BookingApi.Tests.Service;

[Collection("Postgres")]
public class BookingServiceTests(PostgresFixture fixture)
{
    // Far enough ahead that a non-admin can cancel (2h rule) and a waitlist entry is still promotable.
    private static readonly DateTime Slot = DateTime.UtcNow.Date.AddDays(3).AddHours(10);

    private AppDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(fixture.ConnectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
        return new AppDbContext(options);
    }

    // The real audit service on the SAME context, exactly as DI wires it per request.
    private static BookingService BookingServiceFor(AppDbContext context) =>
        new(context, new AuditLogService(context), new RecordingEventOutbox(context));

    // The same wiring, keeping hold of the outbox so a test can see what the service published.
    private static (BookingService Service, RecordingEventOutbox Outbox) BookingServiceWithOutbox(AppDbContext context)
    {
        var outbox = new RecordingEventOutbox(context);
        return (new BookingService(context, new AuditLogService(context), outbox), outbox);
    }

    private static WaitlistService WaitlistServiceFor(AppDbContext context) => new(context, new AuditLogService(context));

    // ---------- seeding (every test gets a fresh resource and fresh users, so tests never interfere) ----------

    private async Task<int> SeedUserAsync(UserRole role = UserRole.User)
    {
        await using var context = CreateContext();
        var user = new UserEntity
        {
            Username = $"u_{Guid.NewGuid():N}",
            PasswordHash = "not-a-real-hash",
            Role = role,
            IsActive = true
        };
        context.Users.Add(user);
        await context.SaveChangesAsync();
        return user.Id;
    }

    private async Task<int> SeedResourceAsync(int capacity)
    {
        await using var context = CreateContext();
        var resource = new ResourceEntity
        {
            Name = "Audit test resource",
            Type = ResourceType.Room,
            Capacity = capacity,
            IsActive = true
        };
        context.Resources.Add(resource);
        await context.SaveChangesAsync();
        return resource.Id;
    }

    private async Task<int> SeedBookingAsync(int resourceId, int userId, DateTime start, DateTime end)
    {
        await using var context = CreateContext();
        var booking = new BookingEntity
        {
            ResourceId = resourceId,
            UserId = userId,
            StartTime = start,
            EndTime = end,
            Status = BookingStatus.Confirmed
        };
        context.Bookings.Add(booking);
        await context.SaveChangesAsync();
        return booking.Id;
    }

    private async Task<int> SeedWaitlistEntryAsync(int resourceId, int userId, DateTime start, DateTime end,
        DateTime createdAt, WaitlistStatus status = WaitlistStatus.Waiting)
    {
        await using var context = CreateContext();
        var entry = new WaitlistEntryEntity
        {
            ResourceId = resourceId,
            UserId = userId,
            RequestedStartTime = start,
            RequestedEndTime = end,
            Status = status,
            CreatedAt = createdAt
        };
        context.WaitlistEntries.Add(entry);
        await context.SaveChangesAsync();
        return entry.Id;
    }

    // ---------- reading ----------

    // EntityId is shared across entity types (a booking and a waitlist entry can both have id 7),
    // so entries are always matched on the action as well as the id.
    private async Task<List<AuditLogEntryEntity>> EntriesAsync(ActionType action, int entityId)
    {
        await using var context = CreateContext();
        return await context.AuditLogEntries.AsNoTracking()
            .Where(e => e.Action == action && e.EntityId == entityId)
            .ToListAsync();
    }

    private async Task<List<AuditLogEntryEntity>> EntriesByUserAsync(int userId)
    {
        await using var context = CreateContext();
        return await context.AuditLogEntries.AsNoTracking().Where(e => e.UserId == userId).ToListAsync();
    }

    private async Task<List<int>> BookingIdsAsync(int resourceId, int userId)
    {
        await using var context = CreateContext();
        return await context.Bookings.AsNoTracking()
            .Where(b => b.ResourceId == resourceId && b.UserId == userId)
            .Select(b => b.Id)
            .ToListAsync();
    }

    private async Task<int> WaitlistEntryIdAsync(int resourceId, int userId)
    {
        await using var context = CreateContext();
        return await context.WaitlistEntries.AsNoTracking()
            .Where(w => w.ResourceId == resourceId && w.UserId == userId)
            .Select(w => w.Id)
            .SingleAsync();
    }

    // ======================= Create =======================

    [Fact]
    public async Task CreateAsync_Success_LogsBookingCreatedWithBookingIdAndUser()
    {
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);

        BookingCreationOutcome outcome;
        await using (var context = CreateContext())
        {
            outcome = await BookingServiceFor(context)
                .CreateAsync(new CreateBookingDto(Slot, Slot.AddHours(1), resourceId), userId, CancellationToken.None);
        }

        Assert.Equal(BookingCreationResult.Success, outcome.Result);
        var bookingId = Assert.Single(await BookingIdsAsync(resourceId, userId));
        var entry = Assert.Single(await EntriesAsync(ActionType.BookingCreated, bookingId));
        Assert.Equal(userId, entry.UserId);
    }

    [Fact]
    public async Task CreateAsync_Success_ReturnsTheSavedBooking_AndNoWaitlistEntry()
    {
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);

        BookingCreationOutcome outcome;
        await using (var context = CreateContext())
        {
            outcome = await BookingServiceFor(context)
                .CreateAsync(new CreateBookingDto(Slot, Slot.AddHours(1), resourceId), userId, CancellationToken.None);
        }

        Assert.Equal(BookingCreationResult.Success, outcome.Result);
        Assert.Null(outcome.WaitlistEntry);
        var booking = Assert.IsType<BookingResponseDto>(outcome.Booking);
        // The id must be the real database id (assigned by SaveChangesAsync), not 0.
        Assert.Equal(Assert.Single(await BookingIdsAsync(resourceId, userId)), booking.Id);
        Assert.Equal(resourceId, booking.ResourceId);
        Assert.Equal(userId, booking.UserId);
        Assert.Equal(Slot, booking.StartTime);
        Assert.Equal(Slot.AddHours(1), booking.EndTime);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
    }

    [Fact]
    public async Task CreateAsync_ResourceFull_WaitListsAndLogsWaitlistEntryCreated_ButNoBookingCreated()
    {
        var holderId = await SeedUserAsync();
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        await SeedBookingAsync(resourceId, holderId, Slot, Slot.AddHours(1));

        BookingCreationOutcome outcome;
        await using (var context = CreateContext())
        {
            outcome = await BookingServiceFor(context)
                .CreateAsync(new CreateBookingDto(Slot, Slot.AddHours(1), resourceId), userId, CancellationToken.None);
        }

        Assert.Equal(BookingCreationResult.WaitListed, outcome.Result);
        var entryId = await WaitlistEntryIdAsync(resourceId, userId);
        var logged = Assert.Single(await EntriesAsync(ActionType.WaitlistEntryCreated, entryId));
        Assert.Equal(userId, logged.UserId);
        Assert.DoesNotContain(await EntriesByUserAsync(userId), e => e.Action == ActionType.BookingCreated);
    }

    [Fact]
    public async Task CreateAsync_ResourceFull_ReturnsTheSavedWaitlistEntry_AndNoBooking()
    {
        var holderId = await SeedUserAsync();
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        await SeedBookingAsync(resourceId, holderId, Slot, Slot.AddHours(1));

        var before = DateTime.UtcNow;
        BookingCreationOutcome outcome;
        await using (var context = CreateContext())
        {
            outcome = await BookingServiceFor(context)
                .CreateAsync(new CreateBookingDto(Slot, Slot.AddHours(1), resourceId), userId, CancellationToken.None);
        }
        var after = DateTime.UtcNow;

        Assert.Equal(BookingCreationResult.WaitListed, outcome.Result);
        Assert.Null(outcome.Booking);
        var entry = Assert.IsType<WaitlistEntryResponseDto>(outcome.WaitlistEntry);

        // The returned entry is the row that was saved: same id (real, not 0), same values.
        await using var verify = CreateContext();
        var row = await verify.WaitlistEntries.AsNoTracking().SingleAsync(w => w.Id == entry.Id);
        Assert.Equal(await WaitlistEntryIdAsync(resourceId, userId), entry.Id);
        Assert.Equal(userId, row.UserId);
        Assert.Equal(resourceId, entry.ResourceId);
        Assert.Equal(Slot, entry.RequestedStartTime);
        Assert.Equal(Slot.AddHours(1), entry.RequestedEndTime);
        Assert.Equal(WaitlistStatus.Waiting, entry.Status);
        Assert.InRange(entry.CreatedAt, before, after);
        // Postgres stores microseconds; the DTO is built from the in-memory DateTime (100 ns ticks), so the value in
        // the 202 body can be up to 1 µs ahead of what a later read returns. Harmless, but not exactly equal.
        Assert.True((entry.CreatedAt - row.CreatedAt).Duration() < TimeSpan.FromMicroseconds(1));
    }

    [Fact]
    public async Task CreateAsync_AlreadyWaitListed_DoesNotLogASecondEntry()
    {
        var holderId = await SeedUserAsync();
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        await SeedBookingAsync(resourceId, holderId, Slot, Slot.AddHours(1));
        var dto = new CreateBookingDto(Slot, Slot.AddHours(1), resourceId);

        BookingCreationOutcome first, second;
        await using (var context = CreateContext())
            first = await BookingServiceFor(context).CreateAsync(dto, userId, CancellationToken.None);
        await using (var context = CreateContext())
            second = await BookingServiceFor(context).CreateAsync(dto, userId, CancellationToken.None);

        Assert.Equal(BookingCreationResult.WaitListed, first.Result);
        Assert.Equal(BookingCreationResult.AlreadyWaitListed, second.Result);
        Assert.Null(second.Booking);
        Assert.Null(second.WaitlistEntry);
        var entryId = await WaitlistEntryIdAsync(resourceId, userId);
        Assert.Equal(entryId, first.WaitlistEntry?.Id);
        Assert.Single(await EntriesAsync(ActionType.WaitlistEntryCreated, entryId));
        Assert.Single(await EntriesByUserAsync(userId));
    }

    [Fact]
    public async Task CreateAsync_UnknownResource_LogsNothing()
    {
        var userId = await SeedUserAsync();

        BookingCreationOutcome outcome;
        await using (var context = CreateContext())
        {
            outcome = await BookingServiceFor(context)
                .CreateAsync(new CreateBookingDto(Slot, Slot.AddHours(1), int.MaxValue), userId, CancellationToken.None);
        }

        Assert.Equal(BookingCreationResult.ResourceNotFound, outcome.Result);
        Assert.Null(outcome.Booking);
        Assert.Null(outcome.WaitlistEntry);
        Assert.Empty(await EntriesByUserAsync(userId));
    }

    // ======================= Cancel =======================

    [Fact]
    public async Task CancelAsync_ByOwner_LogsBookingCancelledWithOwnerAsActor()
    {
        var ownerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        BookingCancellationResult result;
        await using (var context = CreateContext())
            result = await BookingServiceFor(context).CancelAsync(bookingId, ownerId, isAdmin: false, CancellationToken.None);

        Assert.Equal(BookingCancellationResult.Success, result);
        var entry = Assert.Single(await EntriesAsync(ActionType.BookingCancelled, bookingId));
        Assert.Equal(ownerId, entry.UserId);
    }

    [Fact]
    public async Task CancelAsync_ByAdminOnSomeoneElsesBooking_LogsTheAdminAsActor()
    {
        var ownerId = await SeedUserAsync();
        var adminId = await SeedUserAsync(UserRole.Admin);
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        BookingCancellationResult result;
        await using (var context = CreateContext())
            result = await BookingServiceFor(context).CancelAsync(bookingId, adminId, isAdmin: true, CancellationToken.None);

        Assert.Equal(BookingCancellationResult.Success, result);
        var entry = Assert.Single(await EntriesAsync(ActionType.BookingCancelled, bookingId));
        Assert.Equal(adminId, entry.UserId);   // the one who acted, not the booking's owner
    }

    [Fact]
    public async Task CancelAsync_AlreadyCancelled_DoesNotLogASecondEntry()
    {
        var ownerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        BookingCancellationResult first, second;
        await using (var context = CreateContext())
            first = await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);
        await using (var context = CreateContext())
            second = await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);

        Assert.Equal(BookingCancellationResult.Success, first);
        Assert.Equal(BookingCancellationResult.AlreadyCancelled, second);
        Assert.Single(await EntriesAsync(ActionType.BookingCancelled, bookingId));
    }

    [Fact]
    public async Task CancelAsync_TooCloseToStart_NonAdmin_LogsNothing()
    {
        var ownerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var soon = DateTime.UtcNow.AddHours(1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, soon, soon.AddHours(1));

        BookingCancellationResult result;
        await using (var context = CreateContext())
            result = await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);

        Assert.Equal(BookingCancellationResult.TooCloseToStartTime, result);
        Assert.Empty(await EntriesAsync(ActionType.BookingCancelled, bookingId));
    }

    // ======================= Promotion =======================

    [Fact]
    public async Task CancelAsync_PromotingAWaitingUser_LogsCancelled_Promoted_AndBookingCreatedForThePromotedUser()
    {
        var ownerId = await SeedUserAsync();
        var waiterId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));
        var waitlistId = await SeedWaitlistEntryAsync(resourceId, waiterId, Slot, Slot.AddHours(1), DateTime.UtcNow);

        await using (var context = CreateContext())
            await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);

        var cancelled = Assert.Single(await EntriesAsync(ActionType.BookingCancelled, bookingId));
        Assert.Equal(ownerId, cancelled.UserId);

        var promoted = Assert.Single(await EntriesAsync(ActionType.WaitlistEntryPromoted, waitlistId));
        Assert.Equal(waiterId, promoted.UserId);

        var newBookingId = Assert.Single(await BookingIdsAsync(resourceId, waiterId));
        var created = Assert.Single(await EntriesAsync(ActionType.BookingCreated, newBookingId));
        Assert.Equal(waiterId, created.UserId);
    }

    [Fact]
    public async Task CancelAsync_FreeingRoomForTwoWaiters_LogsBothPromotions_IncludingTheLastIteration()
    {
        // Capacity 1, owner holds 10:00-12:00. Two waiters want 10:00-11:00 and 11:00-12:00:
        // both fit in the freed slot, so one cancellation promotes both. The last promotion's
        // entries are the ones that go missing if the final iteration forgets to save.
        var ownerId = await SeedUserAsync();
        var firstWaiterId = await SeedUserAsync();
        var secondWaiterId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(2));
        var now = DateTime.UtcNow;
        var firstEntryId = await SeedWaitlistEntryAsync(resourceId, firstWaiterId, Slot, Slot.AddHours(1), now);
        var secondEntryId = await SeedWaitlistEntryAsync(resourceId, secondWaiterId, Slot.AddHours(1), Slot.AddHours(2), now.AddSeconds(1));

        await using (var context = CreateContext())
            await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);

        Assert.Single(await EntriesAsync(ActionType.BookingCancelled, bookingId));
        Assert.Equal(firstWaiterId, Assert.Single(await EntriesAsync(ActionType.WaitlistEntryPromoted, firstEntryId)).UserId);
        Assert.Equal(secondWaiterId, Assert.Single(await EntriesAsync(ActionType.WaitlistEntryPromoted, secondEntryId)).UserId);

        var firstBookingId = Assert.Single(await BookingIdsAsync(resourceId, firstWaiterId));
        var secondBookingId = Assert.Single(await BookingIdsAsync(resourceId, secondWaiterId));
        Assert.Single(await EntriesAsync(ActionType.BookingCreated, firstBookingId));
        Assert.Single(await EntriesAsync(ActionType.BookingCreated, secondBookingId));
    }

    [Fact]
    public async Task CancelAsync_WithNobodyWaiting_LogsOnlyTheCancellation()
    {
        var ownerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        await using (var context = CreateContext())
            await BookingServiceFor(context).CancelAsync(bookingId, ownerId, false, CancellationToken.None);

        var entry = Assert.Single(await EntriesByUserAsync(ownerId));
        Assert.Equal(ActionType.BookingCancelled, entry.Action);
    }

    // ======================= Published events =======================

    [Fact]
    public async Task CancelAsync_ByAdminOnSomeoneElsesBooking_PublishesBookingCancelledByAdmin_AddressedToTheOwner()
    {
        var ownerId = await SeedUserAsync();
        var adminId = await SeedUserAsync(UserRole.Admin);
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));
        var before = DateTime.UtcNow;

        RecordingEventOutbox outbox;
        await using (var context = CreateContext())
        {
            (var service, outbox) = BookingServiceWithOutbox(context);
            await service.CancelAsync(bookingId, adminId, isAdmin: true, CancellationToken.None);
        }

        var message = Assert.IsType<BookingCancelledByAdmin>(Assert.Single(outbox.Published));
        Assert.Equal(ownerId, message.UserId);   // the person to notify, not the admin who acted
        Assert.Equal(bookingId, message.BookingId);
        Assert.Equal(resourceId, message.ResourceId);
        Assert.Equal("Audit test resource", message.ResourceName);
        Assert.Equal(Slot, message.StartTime);
        Assert.Equal(Slot.AddHours(1), message.EndTime);
        Assert.InRange(message.OccurredAt, before, DateTime.UtcNow);
    }

    [Theory]
    [InlineData(UserRole.User, false)]
    [InlineData(UserRole.Admin, true)]   // an admin cancelling their OWN booking is not "cancelled by someone else"
    public async Task CancelAsync_OwnBooking_PublishesNothing(UserRole role, bool isAdmin)
    {
        var ownerId = await SeedUserAsync(role);
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        BookingCancellationResult result;
        RecordingEventOutbox outbox;
        await using (var context = CreateContext())
        {
            (var service, outbox) = BookingServiceWithOutbox(context);
            result = await service.CancelAsync(bookingId, ownerId, isAdmin, CancellationToken.None);
        }

        Assert.Equal(BookingCancellationResult.Success, result);   // control: the cancellation itself happened
        Assert.Empty(outbox.Published);
    }

    [Fact]
    public async Task CancelAsync_FreeingRoomForTwoWaiters_PublishesOnePromotionPerEntry_WithTheNewBookings()
    {
        // Same layout as the audit test above: one cancellation frees room for both waiters.
        var ownerId = await SeedUserAsync();
        var firstWaiterId = await SeedUserAsync();
        var secondWaiterId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(2));
        var now = DateTime.UtcNow;
        var firstEntryId = await SeedWaitlistEntryAsync(resourceId, firstWaiterId, Slot, Slot.AddHours(1), now);
        var secondEntryId = await SeedWaitlistEntryAsync(resourceId, secondWaiterId, Slot.AddHours(1), Slot.AddHours(2), now.AddSeconds(1));

        RecordingEventOutbox outbox;
        await using (var context = CreateContext())
        {
            (var service, outbox) = BookingServiceWithOutbox(context);
            await service.CancelAsync(bookingId, ownerId, isAdmin: false, CancellationToken.None);
        }

        // The owner cancelled, so there is no BookingCancelledByAdmin: only the two promotions.
        var promotions = outbox.Published.Select(m => Assert.IsType<WaitlistEntryPromoted>(m)).ToList();
        Assert.Equal(2, promotions.Count);

        var first = Assert.Single(promotions, p => p.WaitlistEntryId == firstEntryId);
        Assert.Equal(firstWaiterId, first.UserId);
        Assert.Equal(Assert.Single(await BookingIdsAsync(resourceId, firstWaiterId)), first.BookingId);
        Assert.Equal((Slot, Slot.AddHours(1)), (first.StartTime, first.EndTime));

        var second = Assert.Single(promotions, p => p.WaitlistEntryId == secondEntryId);
        Assert.Equal(secondWaiterId, second.UserId);
        Assert.Equal(Assert.Single(await BookingIdsAsync(resourceId, secondWaiterId)), second.BookingId);
        Assert.Equal((Slot.AddHours(1), Slot.AddHours(2)), (second.StartTime, second.EndTime));

        Assert.All(promotions, p =>
        {
            Assert.Equal(resourceId, p.ResourceId);
            Assert.Equal("Audit test resource", p.ResourceName);
        });
    }

    [Fact]
    public async Task CancelAsync_AlreadyCancelled_PublishesNothingTheSecondTime()
    {
        var ownerId = await SeedUserAsync();
        var adminId = await SeedUserAsync(UserRole.Admin);
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        RecordingEventOutbox first, second;
        await using (var context = CreateContext())
        {
            (var service, first) = BookingServiceWithOutbox(context);
            await service.CancelAsync(bookingId, adminId, isAdmin: true, CancellationToken.None);
        }
        await using (var context = CreateContext())
        {
            (var service, second) = BookingServiceWithOutbox(context);
            Assert.Equal(BookingCancellationResult.AlreadyCancelled,
                await service.CancelAsync(bookingId, adminId, isAdmin: true, CancellationToken.None));
        }

        Assert.Single(first.Published);   // control: the same call does publish the first time
        Assert.Empty(second.Published);
    }

    [Fact]
    public async Task CancelAsync_TooCloseToStart_PublishesNoPromotion_AndTheEntryKeepsWaiting()
    {
        var ownerId = await SeedUserAsync();
        var waiterId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var soon = DateTime.UtcNow.AddHours(1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, soon, soon.AddHours(1));
        var entryId = await SeedWaitlistEntryAsync(resourceId, waiterId, soon, soon.AddHours(1), DateTime.UtcNow);

        BookingCancellationResult result;
        RecordingEventOutbox outbox;
        await using (var context = CreateContext())
        {
            (var service, outbox) = BookingServiceWithOutbox(context);
            result = await service.CancelAsync(bookingId, ownerId, isAdmin: false, CancellationToken.None);
        }

        Assert.Equal(BookingCancellationResult.TooCloseToStartTime, result);
        Assert.Empty(outbox.Published);
        await using var check = CreateContext();
        Assert.Equal(WaitlistStatus.Waiting, (await check.WaitlistEntries.AsNoTracking().SingleAsync(w => w.Id == entryId)).Status);
    }

    [Fact]
    public async Task CancelAsync_SomeoneElsesBookingAsANormalUser_ReturnsNotFound_AndPublishesNothing()
    {
        var ownerId = await SeedUserAsync();
        var strangerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var bookingId = await SeedBookingAsync(resourceId, ownerId, Slot, Slot.AddHours(1));

        BookingCancellationResult result;
        RecordingEventOutbox outbox;
        await using (var context = CreateContext())
        {
            (var service, outbox) = BookingServiceWithOutbox(context);
            result = await service.CancelAsync(bookingId, strangerId, isAdmin: false, CancellationToken.None);
        }

        Assert.Equal(BookingCancellationResult.NotFound, result);
        Assert.Empty(outbox.Published);
    }

    // ======================= Withdraw =======================

    [Fact]
    public async Task WithdrawAsync_WaitingEntry_LogsWaitlistEntryWithdrawn()
    {
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var entryId = await SeedWaitlistEntryAsync(resourceId, userId, Slot, Slot.AddHours(1), DateTime.UtcNow);

        WithdrawWaitlistResult result;
        await using (var context = CreateContext())
            result = await WaitlistServiceFor(context).WithdrawAsync(entryId, userId, CancellationToken.None);

        Assert.Equal(WithdrawWaitlistResult.Success, result);
        var entry = Assert.Single(await EntriesAsync(ActionType.WaitlistEntryWithdrawn, entryId));
        Assert.Equal(userId, entry.UserId);
    }

    [Fact]
    public async Task WithdrawAsync_CalledTwice_IsIdempotent_AndLogsOnce()
    {
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var entryId = await SeedWaitlistEntryAsync(resourceId, userId, Slot, Slot.AddHours(1), DateTime.UtcNow);

        WithdrawWaitlistResult first, second;
        await using (var context = CreateContext())
            first = await WaitlistServiceFor(context).WithdrawAsync(entryId, userId, CancellationToken.None);
        await using (var context = CreateContext())
            second = await WaitlistServiceFor(context).WithdrawAsync(entryId, userId, CancellationToken.None);

        Assert.Equal(WithdrawWaitlistResult.Success, first);
        Assert.Equal(WithdrawWaitlistResult.Success, second);
        Assert.Single(await EntriesAsync(ActionType.WaitlistEntryWithdrawn, entryId));
    }

    [Fact]
    public async Task WithdrawAsync_AlreadyPromotedEntry_ReturnsNotWaiting_AndLogsNothing()
    {
        var userId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var entryId = await SeedWaitlistEntryAsync(resourceId, userId, Slot, Slot.AddHours(1), DateTime.UtcNow, WaitlistStatus.Promoted);

        WithdrawWaitlistResult result;
        await using (var context = CreateContext())
            result = await WaitlistServiceFor(context).WithdrawAsync(entryId, userId, CancellationToken.None);

        Assert.Equal(WithdrawWaitlistResult.NotWaiting, result);
        Assert.Empty(await EntriesAsync(ActionType.WaitlistEntryWithdrawn, entryId));
    }

    [Fact]
    public async Task WithdrawAsync_SomeoneElsesEntry_ReturnsNotFound_AndLogsNothing()
    {
        var ownerId = await SeedUserAsync();
        var strangerId = await SeedUserAsync();
        var resourceId = await SeedResourceAsync(capacity: 1);
        var entryId = await SeedWaitlistEntryAsync(resourceId, ownerId, Slot, Slot.AddHours(1), DateTime.UtcNow);

        WithdrawWaitlistResult result;
        await using (var context = CreateContext())
            result = await WaitlistServiceFor(context).WithdrawAsync(entryId, strangerId, CancellationToken.None);

        Assert.Equal(WithdrawWaitlistResult.NotFound, result);
        Assert.Empty(await EntriesAsync(ActionType.WaitlistEntryWithdrawn, entryId));
    }
}