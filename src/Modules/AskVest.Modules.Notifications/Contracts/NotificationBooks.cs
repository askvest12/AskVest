namespace AskVest.Modules.Notifications.Contracts;

public static class NotificationBooks
{
    public const string Account = "account";
    public const string Real = "real";
    public const string Practice = "practice";

    public static readonly IReadOnlyList<string> All = [Account, Real, Practice];
}
