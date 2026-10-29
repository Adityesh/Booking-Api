using BookingApi.Data;
using Wolverine.EntityFrameworkCore;

namespace BookingApi.Service;

public class WolverineOutbox(IDbContextOutbox<AppDbContext> outboxContext) : IEventOutbox
{
    public Task PublishAsync<T>(T message) => outboxContext.PublishAsync(message).AsTask();

    public async Task SaveChangesAndCommitAsync(CancellationToken token)
    {
        await outboxContext.SaveChangesAndFlushMessagesAsync(token);
    }
}