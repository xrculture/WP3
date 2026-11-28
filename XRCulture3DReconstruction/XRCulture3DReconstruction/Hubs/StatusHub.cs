using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Hubs
{
    [AllowAnonymous]
    public class StatusHub : Hub
    {
        private readonly IConnectionStateService _connectionState;

        public StatusHub(IConnectionStateService connectionState)
        {
            _connectionState = connectionState;
        }

        public async Task JoinGroup(string signalRGroupName)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, signalRGroupName);
            await _connectionState.AddConnectionToGroup(Context.ConnectionId, signalRGroupName);
        }

        public async Task LeaveGroup(string signalRGroupName)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, signalRGroupName);
            await _connectionState.RemoveConnectionFromGroup(Context.ConnectionId, signalRGroupName);
        }

        public override async Task OnDisconnectedAsync(Exception? exception)
        {
            await _connectionState.RemoveConnection(Context.ConnectionId);
            await base.OnDisconnectedAsync(exception);
        }
    }
}