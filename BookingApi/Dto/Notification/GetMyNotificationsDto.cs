namespace BookingApi.Dto.Notification;

public record GetMyNotificationsDto(bool UnreadOnly = false, int Page = 1, int PageSize = 20);