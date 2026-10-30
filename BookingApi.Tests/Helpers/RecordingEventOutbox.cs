using BookingApi.Data;
using BookingApi.Service;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Tests.Helpers;

// Stands in for WolverineOutbox in service tests, which build services with `new` and have no Wolverine runtime.
// SaveChangesAndCommitAsync does what Wolverine's SaveChangesAndFlushMessagesAsync does to the database: save, then
// commit the CURRENT transaction if there is one. Messages are only kept in Published, nothing is sent.
public class RecordingEventOutbox(AppDbContext context) : IEventOutbox
{
    public List<object> Published { get; } = [];

    public Task PublishAsync<T>(T message)
    {
        Published.Add(message!);
        return Task.CompletedTask;
    }

    public async Task SaveChangesAndCommitAsync(CancellationToken token)
    {
        await context.SaveChangesAsync(token);
        if (context.Database.CurrentTransaction != null) await context.Database.CommitTransactionAsync(token);
    }
}
