namespace BookingApi.Notifications.Data;

public class NotificationEntity
{
    public int Id { get; set; }
    public int UserId { get; set; }
    public required string Message { get; set; } = string.Empty;
    public Guid MessageId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ReadAt { get; set; }
    public DateTime? EmailSentAt { get; set; }
    public NotificationType Type { get; set; }
}