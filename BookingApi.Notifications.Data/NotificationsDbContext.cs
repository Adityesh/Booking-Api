using Microsoft.EntityFrameworkCore;

namespace BookingApi.Notifications.Data;

public class NotificationsDbContext(DbContextOptions<NotificationsDbContext> options) : DbContext(options)
{
    public DbSet<NotificationEntity> Notifications => Set<NotificationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema("notifications");
        
        modelBuilder.Entity<NotificationEntity>()
            .Property(n => n.Type)
            .HasConversion<string>();
        
        modelBuilder.Entity<NotificationEntity>()
            .HasIndex(n => n.MessageId)
            .IsUnique();

        modelBuilder.Entity<NotificationEntity>()
            .HasIndex(n => new { n.UserId, n.CreatedAt })
            .IsDescending(false, true);
        
        modelBuilder.Entity<NotificationEntity>()
            .Property(n => n.Message)
            .HasMaxLength(500);
    }
}