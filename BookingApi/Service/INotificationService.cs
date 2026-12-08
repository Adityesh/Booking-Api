using BookingApi.Dto;
using BookingApi.Dto.Notification;

namespace BookingApi.Service;

public interface INotificationService
{
    Task<PagedResult<NotificationResponseDto>> GetAllAsync(GetMyNotificationsDto dto, int userId, CancellationToken token = default);
    Task<UnreadCountDto> GetCountAsync(int userId, CancellationToken token = default);
    Task<ReadNotificationResult> ReadNotificationAsync(int notificationId, int userId, CancellationToken token = default);
    Task BulkReadNotificationsAsync(int userId, CancellationToken token = default);
}