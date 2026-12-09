using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace XRCulture3DReconstruction.Hubs
{
    [Authorize]
    public class LibraryHub : Hub
    {
        public const string AdminGroup = "library-admins";

        public static string UserGroup(string owner) => $"library-user-{owner.ToLowerInvariant()}";

        public override async Task OnConnectedAsync()
        {
            var user = Context.User!;
            var group = user.IsInRole("admin") ? AdminGroup : UserGroup(user.Identity!.Name!);

            await Groups.AddToGroupAsync(Context.ConnectionId, group);
            await base.OnConnectedAsync();
        }
    }
}
