namespace AskVest.Modules.Notifications;

public static class NotificationsEndpointsExtensions
{
    public static void MapNotificationsEndpoints(this Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
    {
        Endpoints.NotificationEndpoints.Map(api);
        Endpoints.SupportEndpoints.Map(api);
    }
}
