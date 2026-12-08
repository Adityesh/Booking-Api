using BookingApi.Dto;
using BookingApi.Dto.Notification;
using BookingApi.Notifications.Data;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Service;

public class NotificationService(NotificationsDbContext notificationsDb) : INotificationService
{
    public async Task<PagedResult<NotificationResponseDto>> GetAllAsync(GetMyNotificationsDto dto, int userId, CancellationToken token)
    {
        var baseQuery = notificationsDb.Notifications
            .Where(n => n.UserId == userId);

        if (dto.UnreadOnly)
        {
            baseQuery = baseQuery.Where(n => n.ReadAt == null);
        }
        
        var count =  await baseQuery.CountAsync(token);
        
        var data = await baseQuery
            .OrderByDescending(n => n.CreatedAt)
            .ThenByDescending(n => n.Id)
            .Skip((dto.Page - 1) * dto.PageSize)
            .Take(dto.PageSize)
            .Select(n => new NotificationResponseDto(n.Id, n.Type, n.Message, n.CreatedAt, n.ReadAt))
            .ToListAsync(token);
        
        return new PagedResult<NotificationResponseDto>(dto.Page, dto.PageSize, count, data);
    }

    public async Task<UnreadCountDto> GetCountAsync(int userId, CancellationToken token)
    {
        var count = await notificationsDb.Notifications
            .CountAsync(n => n.UserId == userId && n.ReadAt == null, token);
        return  new UnreadCountDto(count);
    }

    public async Task<ReadNotificationResult> ReadNotificationAsync(int notificationId, int userId, CancellationToken token)
    {
        var updateCount = await notificationsDb.Notifications
            .Where(n => n.Id == notificationId && n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(n => n.ReadAt, DateTime.UtcNow), token);

        if (updateCount == 0)
        {
            var notificationExists = await notificationsDb.Notifications.AnyAsync(n => n.Id == notificationId && n.UserId == userId, token);
            if (!notificationExists) return ReadNotificationResult.NotFound;
        }
        
        return ReadNotificationResult.Success;
    }

    public async Task BulkReadNotificationsAsync(int userId, CancellationToken token)
    {
        await notificationsDb.Notifications
            .Where(n => n.UserId == userId && n.ReadAt == null)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(n => n.ReadAt, DateTime.UtcNow), token);
    }
}