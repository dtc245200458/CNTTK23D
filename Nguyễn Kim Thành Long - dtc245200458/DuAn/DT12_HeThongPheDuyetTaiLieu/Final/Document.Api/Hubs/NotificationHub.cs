using Microsoft.AspNetCore.SignalR;

namespace Document.Api.Hubs;

public sealed class NotificationHub : Hub
{
    public async Task JoinUserChannel(string username)
    {
        if (!string.IsNullOrWhiteSpace(username))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, NormalizeGroup(username));
        }
    }

    public async Task LeaveUserChannel(string username)
    {
        if (!string.IsNullOrWhiteSpace(username))
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, NormalizeGroup(username));
        }
    }

    public static string NormalizeGroup(string username) =>
        $"user:{username.Trim().ToLowerInvariant()}";
}
