using BookingApi.Notifications.Data;

namespace BookingApi.Dto.Notification;

public record NotificationResponseDto(int Id, NotificationType Type, string Message, DateTime CreatedAt, DateTime? ReadAt);