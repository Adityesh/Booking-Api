using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace BookingApi.Hubs;

[Authorize]
public class NotificationHub : Hub
{
    public const string NotificationCreated = "notificationCreated";
}
