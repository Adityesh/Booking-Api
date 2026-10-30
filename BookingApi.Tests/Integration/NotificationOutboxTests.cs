using System.Net;
using BookingApi.Contracts.Events;
using BookingApi.Data;
using BookingApi.Tests.Fixtures;
using Wolverine.Tracking;

namespace BookingApi.Tests.Integration;

// The real pipeline, with the real WolverineOutbox: the event leaves through Wolverine's outbox, routed to its
// exchange. External transports are disabled in ApiFactory, so nothing reaches RabbitMQ; Wolverine's tracking
// still records the envelope it sent.
[Collection("Postgres")]
public class NotificationOutboxTests(PostgresFixture fixture) : ApiTestBase(fixture)
{
    [Fact]
    public async Task AdminCancellingSomeonesBooking_SendsBookingCancelledByAdmin_ToItsExchange()
    {
        var owner = await SeedUserAsync();
        var admin = await CreateUserWithTokenAsync(UserRole.Admin);
        var resourceId = await SeedResourceAsync();
        var bookingId = await SeedBookingAsync(resourceId, owner.Id);
        using var client = CreateClient(admin.Token);

        HttpResponseMessage? response = null;
        var session = await Factory.AppHost.TrackActivity()
            .Timeout(TimeSpan.FromSeconds(10))
            .ExecuteAndWaitAsync((Func<Wolverine.IMessageContext, Task>)(async _ =>
                response = await client.PostAsync($"{Routes.Booking}/{bookingId}/cancel", content: null)));

        Assert.Equal(HttpStatusCode.NoContent, response!.StatusCode);
        var envelope = session.Sent.SingleEnvelope<BookingCancelledByAdmin>();
        var message = Assert.IsType<BookingCancelledByAdmin>(envelope.Message);
        Assert.Equal(owner.Id, message.UserId);
        Assert.Equal(bookingId, message.BookingId);
        Assert.Contains("booking-cancelled-by-admin", envelope.Destination!.ToString());
    }

    [Fact]
    public async Task OwnerCancellingTheirOwnBooking_SendsNothing()
    {
        var owner = await CreateUserWithTokenAsync();
        var resourceId = await SeedResourceAsync();
        var bookingId = await SeedBookingAsync(resourceId, owner.Id);
        using var client = CreateClient(owner.Token);

        HttpResponseMessage? response = null;
        var session = await Factory.AppHost.TrackActivity()
            .Timeout(TimeSpan.FromSeconds(10))
            .ExecuteAndWaitAsync((Func<Wolverine.IMessageContext, Task>)(async _ =>
                response = await client.PostAsync($"{Routes.Booking}/{bookingId}/cancel", content: null)));

        Assert.Equal(HttpStatusCode.NoContent, response!.StatusCode);   // control: the cancellation went through
        Assert.Empty(session.Sent.Envelopes());
    }
}
