using AskVest.Modules.Practice.Contracts;
using AskVest.Modules.Practice.Domain;
using AskVest.Modules.Practice.Persistence;
using AskVest.Modules.Practice.Persistence.Entities;
using AskVest.Modules.Practice.Services;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Practice.Services;

/// <summary>
/// The only public surface of the Practice module for other modules.
/// </summary>
internal sealed class PracticeContractService(PracticeDbContext db) : IPractice
{
    public async Task<PracticeAccountInfo> GetAccountInfoAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var account = await db.PracticeAccounts.AsNoTracking()
            .FirstOrDefaultAsync(row => row.UserId == userId, cancellationToken);
        return account is null
            ? new PracticeAccountInfo(false, null, 0, null)
            : new PracticeAccountInfo(true, account.StartedAt, account.ResetCount, account.LastResetAt);
    }

    public async Task<IReadOnlyList<PracticeOrderSummary>> GetOrdersSinceAsync(
        Guid userId,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        var orders = await db.PracticeOrders.AsNoTracking()
            .Where(order => order.UserId == userId && order.CreatedAt >= since)
            .OrderBy(order => order.CreatedAt)
            .ToListAsync(cancellationToken);
        if (orders.Count == 0)
        {
            return [];
        }

        var assetCodes = orders.Select(order => order.InstrumentId).Distinct().ToList();
        var mappings = await db.PracticeInstruments.AsNoTracking()
            .Where(row => assetCodes.Contains(row.InstrumentId))
            .ToDictionaryAsync(row => row.InstrumentId, row => row.AssetCode, StringComparer.Ordinal, cancellationToken);

        return orders.Select(order => new PracticeOrderSummary(
            order.Id,
            order.InstrumentId,
            mappings.GetValueOrDefault(order.InstrumentId),
            PracticeText.ToDb(order.Side),
            PracticeText.ToDb(order.Type),
            PracticeText.ToDb(order.State),
            order.RequestedAmount,
            order.RequestedQuantity,
            order.SellAll,
            order.StopPrice,
            order.FilledQuantity,
            order.FillPrice,
            order.CashAmount,
            order.Fee,
            order.CreatedAt,
            order.FilledAt,
            order.CancelledAt)).ToList();
    }

    public async Task<IReadOnlyList<PracticeOrderActivity>> GetOrderActivityPageAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var connection = db.Database.GetDbConnection();
        var closeConnection = connection.State != System.Data.ConnectionState.Open;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        var hasPosition = before is not null && beforeId is not null;
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT o.id
            FROM practice.practice_orders o
            WHERE o.user_id = @userId
              AND (@hasPosition = FALSE
                   OR COALESCE(o.filled_at, o.cancelled_at, o.created_at) < @before
                   OR (COALESCE(o.filled_at, o.cancelled_at, o.created_at) = @before
                       AND o.id < @beforeId::uuid))
            ORDER BY COALESCE(o.filled_at, o.cancelled_at, o.created_at) DESC, o.id DESC
            LIMIT @limit
            """;
        AddParameter(command, "userId", userId);
        AddParameter(command, "hasPosition", hasPosition);
        AddParameter(command, "before", hasPosition ? before!.Value.UtcDateTime : (object)DBNull.Value);
        AddParameter(command, "beforeId", hasPosition ? beforeId!.Value : (object)DBNull.Value);
        AddParameter(command, "limit", limit);

        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            ids.Add(await reader.GetFieldValueAsync<Guid>(0, cancellationToken));
        }

        await reader.DisposeAsync();
        if (closeConnection)
        {
            await connection.CloseAsync();
        }

        if (ids.Count == 0)
        {
            return [];
        }

        var orders = await db.PracticeOrders.AsNoTracking()
            .Where(order => order.UserId == userId && ids.Contains(order.Id))
            .ToListAsync(cancellationToken);
        var assetCodes = orders.Select(order => order.InstrumentId).Distinct().ToList();
        var mappings = await db.PracticeInstruments.AsNoTracking()
            .Where(row => assetCodes.Contains(row.InstrumentId))
            .ToDictionaryAsync(row => row.InstrumentId, row => row.AssetCode, StringComparer.Ordinal, cancellationToken);

        return orders
            .Select(order => ToActivity(order, mappings.GetValueOrDefault(order.InstrumentId)))
            .OrderByDescending(item => item.ActivityAt)
            .ThenByDescending(item => item.OrderId)
            .ToList();
    }

    public async Task<PracticeOrderActivity?> GetOrderActivityAsync(
        Guid userId,
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        var order = await db.PracticeOrders.AsNoTracking()
            .FirstOrDefaultAsync(row => row.UserId == userId && row.Id == orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var assetCode = await db.PracticeInstruments.AsNoTracking()
            .Where(row => row.InstrumentId == order.InstrumentId)
            .Select(row => row.AssetCode)
            .FirstOrDefaultAsync(cancellationToken);
        return ToActivity(order, assetCode);
    }

    private static PracticeOrderActivity ToActivity(PracticeOrder order, string? assetCode)
    {
        var activityAt = order.FilledAt ?? order.CancelledAt ?? order.CreatedAt;
        return new PracticeOrderActivity(
            order.Id,
            order.InstrumentId,
            assetCode,
            PracticeText.ToDb(order.Side),
            PracticeText.ToDb(order.Type),
            PracticeText.ToDb(order.State),
            order.RequestedAmount,
            order.RequestedQuantity,
            order.SellAll,
            order.StopPrice,
            order.FilledQuantity,
            order.FillPrice,
            order.CashAmount,
            order.Fee,
            order.CreatedAt,
            order.FilledAt,
            order.CancelledAt,
            activityAt);
    }

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    public async Task<IReadOnlyDictionary<string, string>> GetInstrumentIdsForAssetCodesAsync(
        IReadOnlyList<string> assetCodes,
        CancellationToken cancellationToken = default)
    {
        if (assetCodes.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var rows = await db.PracticeInstruments.AsNoTracking()
            .Where(row => assetCodes.Contains(row.AssetCode))
            .Select(row => new { row.AssetCode, row.InstrumentId })
            .ToListAsync(cancellationToken);
        return rows.ToDictionary(row => row.AssetCode, row => row.InstrumentId, StringComparer.Ordinal);
    }
}
