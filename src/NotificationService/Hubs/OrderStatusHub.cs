using Microsoft.AspNetCore.SignalR;

namespace NotificationService.Hubs;

public class OrderStatusHub(ILogger<OrderStatusHub> logger) : Hub
{
    public override Task OnConnectedAsync()
    {
        logger.LogInformation("Client ket noi SignalR: {ConnectionId}", Context.ConnectionId);
        return base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        logger.LogInformation("Client ngat ket noi SignalR: {ConnectionId}", Context.ConnectionId);
        return base.OnDisconnectedAsync(exception);
    }
}
