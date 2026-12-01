using AskVest.SharedKernel;

namespace AskVest.Modules.Notifications.Contracts;

/// <summary>
/// The single write path for in-app notifications. Owning modules call this
/// when one of their events completes; it is the only code allowed to create
/// notification rows. Push delivery is not part of this contract.
/// </summary>
public interface INotifications
{
    Task<Result> NotifyAsync(NotificationRequest request, CancellationToken cancellationToken);
}
