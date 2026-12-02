using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Hubs
{
    [Authorize]
    public class StatusHub : Hub
    {
        private readonly IConnectionStateService _connectionState;

        public StatusHub(IConnectionStateService connectionState)
        {
            _connectionState = connectionState;
        }

        public override async Task OnConnectedAsync()
        {
            var groupName = Context.User?.Identity?.Name;
            if (string.IsNullOrEmpty(groupName))
            {
                Context.Abort();
                return;
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, groupName);
            await _connectionState.AddConnectionToGroup(Context.ConnectionId, groupName);
            await base.OnConnectedAsync();
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            await _connectionState.RemoveConnection(Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }
    }
}