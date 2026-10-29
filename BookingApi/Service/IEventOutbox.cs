namespace BookingApi.Service;

public interface IEventOutbox
{
    Task PublishAsync<T>(T message);
    Task SaveChangesAndCommitAsync(CancellationToken token);
}