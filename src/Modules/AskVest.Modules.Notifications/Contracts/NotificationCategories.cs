namespace AskVest.Modules.Notifications.Contracts;

public static class NotificationCategories
{
    public const string Security = "security";
    public const string Funding = "funding";
    public const string Trading = "trading";
    public const string Gifts = "gifts";
    public const string System = "system";

    public static readonly IReadOnlyList<string> All =
        [Security, Funding, Trading, Gifts, System];
}
