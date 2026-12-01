namespace AskVest.Modules.Gifts;

public static class GiftsEndpointsExtensions
{
    public static void MapGiftsEndpoints(this Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
    {
        Endpoints.GiftsEndpoints.Map(api);
    }
}
