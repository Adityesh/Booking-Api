using BookingApi.Contracts.Events;
using BookingApi.Hubs;
using Microsoft.AspNetCore.SignalR;

namespace BookingApi.Handlers;

public class NotificationCreatedHandler
{
    public async Task Handle(NotificationCreated notification, IHubContext<NotificationHub> hub, CancellationToken ct)
    {
        await hub.Clients.User(notification.UserId.ToString())
            .SendAsync(NotificationHub.NotificationCreated, new { notification.NotificationId }, ct);
    }
}