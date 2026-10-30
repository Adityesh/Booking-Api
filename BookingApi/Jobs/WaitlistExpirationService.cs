using BookingApi.Contracts.Events;
using BookingApi.Data;
using BookingApi.Dto.AuditLog;
using BookingApi.Service;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Jobs;

public class WaitlistExpirationService(IServiceScopeFactory scopeFactory, ILogger<WaitlistExpirationService> logger) : BackgroundService
{
    private record ExpiredEntryRow(int Id, int UserId, int ResourceId, string ResourceName, DateTime RequestedStartTime, DateTime RequestedEndTime);

    // The sweep itself, separate from the loop so it can be tested with a fixed "now".
    public static async Task<List<int>> ExpireStaleEntriesAsync(AppDbContext context, IEventOutbox eventOutbox, IAuditLogService auditLogService, DateTime now, CancellationToken token)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        // The join is only there to snapshot the resource name for the event. Every column is qualified (both tables
        // have an id), and the result columns are snake_case because SqlQuery<T> maps them through the naming convention.
        var result = await context.Database
            .SqlQuery<ExpiredEntryRow>(
                $"""
                 UPDATE waitlist_entries w SET status = {nameof(WaitlistStatus.Expired)}
                 FROM resources r
                 WHERE r.id = w.resource_id AND w.status = {nameof(WaitlistStatus.Waiting)} AND w.requested_start_time <= {now}
                 RETURNING w.id, w.user_id, w.resource_id, r.name AS resource_name, w.requested_start_time, w.requested_end_time
                 """).ToListAsync(token);
        foreach (var row in result)
        {
            await eventOutbox.PublishAsync(new WaitlistEntryExpired(row.UserId, row.Id, row.ResourceId,
                row.ResourceName, row.RequestedStartTime, row.RequestedEndTime, now));
            auditLogService.CreateLog(new CreateAuditLogDto(row.Id, null, ActionType.WaitlistEntryExpired));
        }

        await eventOutbox.SaveChangesAndCommitAsync(token);

        return result.Select(x => x.Id).ToList();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {

            try
            {
                using var scope = scopeFactory.CreateScope();
                var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var auditLogService = scope.ServiceProvider.GetRequiredService<IAuditLogService>();
                var eventOutboxService = scope.ServiceProvider.GetRequiredService<IEventOutbox>();
                var expired = await ExpireStaleEntriesAsync(context, eventOutboxService, auditLogService, DateTime.UtcNow, stoppingToken);
                if (expired.Count > 0) logger.LogInformation("Expired {Count} waitlist entries", expired.Count);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Waitlist expiration sweep failed.");   // no rethrow: that would stop the host
            }

            await Task.Delay(TimeSpan.FromMinutes(20), stoppingToken);
        }
    }
}