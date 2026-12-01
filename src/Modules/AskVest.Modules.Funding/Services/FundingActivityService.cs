using System.Data;
using AskVest.Modules.Funding.Contracts;
using AskVest.Modules.Funding.Domain;
using AskVest.Modules.Funding.Persistence;
using AskVest.Modules.Funding.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Funding.Services;

/// <summary>
/// Read-only funding activity for cross-module feeds. One UNION query over
/// the four user-visible funding tables keeps pagination a single keyset.
/// </summary>
internal sealed class FundingActivityService(FundingDbContext db) : IFundingActivity
{
    private static readonly HashSet<string> AllKinds = new(StringComparer.Ordinal)
    {
        "deposit", "deposit_intent", "withdrawal", "conversion",
    };

    public async Task<IReadOnlyList<FundingActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        IReadOnlyCollection<string>? kinds,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var wanted = kinds is null
            ? AllKinds
            : new HashSet<string>(kinds.Where(AllKinds.Contains), StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            return [];
        }

        var hasPosition = before is not null && beforeId is not null;
        var connection = db.Database.GetDbConnection();
        var closeConnection = connection.State != ConnectionState.Open;
        if (closeConnection)
        {
            await connection.OpenAsync(cancellationToken);
        }

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT t.kind, t.id, t.at, t.state, t.amount, t.currency, t.detail_code
            FROM (
                SELECT 'deposit' AS kind, d.id, d.created_at AS at, d.state, d.amount,
                       d.currency, d.detail_code
                FROM funding.deposits d WHERE d.user_id = @userId
                UNION ALL
                SELECT 'deposit_intent', i.id, i.created_at, i.state, i.amount,
                       i.currency, i.detail_code
                FROM funding.deposit_intents i
                WHERE i.user_id = @userId AND i.state = 'open'
                UNION ALL
                SELECT 'withdrawal', w.id, COALESCE(w.requested_at, w.created_at), w.state,
                       w.total_debited, w.currency, w.detail_code
                FROM funding.withdrawals w
                WHERE w.user_id = @userId AND w.state <> 'previewed'
                UNION ALL
                SELECT 'conversion', c.id, c.created_at, c.state, c.source_amount,
                       c.source_currency, NULL::text
                FROM funding.conversions c WHERE c.user_id = @userId
            ) t
            WHERE t.kind = ANY(@kinds)
              AND (@hasPosition = FALSE
                   OR t.at < @before
                   OR (t.at = @before AND t.id < @beforeId::uuid))
            ORDER BY t.at DESC, t.id DESC
            LIMIT @limit
            """;
        AddParameter(command, "userId", userId);
        AddParameter(command, "kinds", wanted.ToArray());
        AddParameter(command, "hasPosition", hasPosition);
        AddParameter(command, "before", hasPosition ? before!.Value.UtcDateTime : (object)DBNull.Value);
        AddParameter(command, "beforeId", hasPosition ? beforeId!.Value : (object)DBNull.Value);
        AddParameter(command, "limit", limit);

        var items = new List<FundingActivityItem>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var kind = await reader.GetFieldValueAsync<string>(0, cancellationToken);
            var state = await reader.GetFieldValueAsync<string>(3, cancellationToken);
            var atValue = await reader.GetFieldValueAsync<object>(2, cancellationToken);
            items.Add(new FundingActivityItem(
                kind,
                await reader.GetFieldValueAsync<Guid>(1, cancellationToken),
                atValue is DateTime at
                    ? new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc))
                    : (DateTimeOffset)atValue,
                NormalizeStatus(kind, state),
                await reader.GetFieldValueAsync<decimal>(4, cancellationToken),
                await reader.GetFieldValueAsync<string>(5, cancellationToken),
                await reader.IsDBNullAsync(6, cancellationToken)
                    ? null
                    : await reader.GetFieldValueAsync<string>(6, cancellationToken)));
        }

        await reader.DisposeAsync();
        if (closeConnection)
        {
            await connection.CloseAsync();
        }

        return items;
    }

    public async Task<FundingActivityDetail?> GetActivityDetailAsync(
        Guid userId,
        string kind,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        return kind switch
        {
            "deposit" => await DepositDetail(userId, id, cancellationToken),
            "deposit_intent" => await IntentDetail(userId, id, cancellationToken),
            "withdrawal" => await WithdrawalDetail(userId, id, cancellationToken),
            "conversion" => await ConversionDetail(userId, id, cancellationToken),
            _ => null,
        };
    }

    private async Task<FundingActivityDetail?> DepositDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Deposits.AsNoTracking()
            .Where(d => d.UserId == userId && d.Id == id)
            .Select(d => new
            {
                d.Id, d.State, d.Amount, d.Currency, d.ProviderFee, d.DetailCode,
                d.CreatedAt, d.UpdatedAt, d.CreditedAt, d.ReversedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        return new FundingActivityDetail(
            "deposit", row.Id, NormalizeStatus("deposit", FundingText.ToDb(row.State)),
            row.CreditedAt ?? row.ReversedAt ?? row.CreatedAt,
            row.Amount, row.Currency,
            row.ProviderFee > 0 ? row.ProviderFee : null,
            row.ProviderFee > 0 ? row.Currency : null,
            row.ProviderFee > 0 ? row.ProviderFee : null,
            row.DetailCode, row.CreatedAt, row.UpdatedAt);
    }

    private async Task<FundingActivityDetail?> IntentDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.DepositIntents.AsNoTracking()
            .Where(i => i.UserId == userId && i.Id == id)
            .Select(i => new { i.Id, i.State, i.Amount, i.Currency, i.DetailCode, i.CreatedAt, i.UpdatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        return new FundingActivityDetail(
            "deposit_intent", row.Id, NormalizeStatus("deposit_intent", row.State),
            row.CreatedAt, row.Amount, row.Currency,
            null, null, null, row.DetailCode, row.CreatedAt, row.UpdatedAt);
    }

    private async Task<FundingActivityDetail?> WithdrawalDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Withdrawals.AsNoTracking()
            .Where(w => w.UserId == userId && w.Id == id)
            .Select(w => new
            {
                w.Id, w.State, w.ReceiveAmount, w.FeeAmount, w.TotalDebited, w.Currency,
                w.DetailCode, w.CreatedAt, w.RequestedAt, w.UpdatedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        return new FundingActivityDetail(
            "withdrawal", row.Id, NormalizeStatus("withdrawal", FundingText.ToDb(row.State)),
            row.RequestedAt ?? row.CreatedAt,
            row.TotalDebited, row.Currency,
            row.ReceiveAmount, row.Currency,
            row.FeeAmount, row.DetailCode, row.CreatedAt, row.UpdatedAt);
    }

    private async Task<FundingActivityDetail?> ConversionDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Conversions.AsNoTracking()
            .Where(c => c.UserId == userId && c.Id == id)
            .Select(c => new
            {
                c.Id, c.State, c.SourceAmount, c.SourceCurrency, c.ReceiveAmount,
                c.TargetCurrency, c.FeeAmount, c.CreatedAt, c.CompletedAt,
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null)
        {
            return null;
        }

        return new FundingActivityDetail(
            "conversion", row.Id, NormalizeStatus("conversion", FundingText.ToDb(row.State)),
            row.CompletedAt ?? row.CreatedAt,
            row.SourceAmount, row.SourceCurrency,
            row.ReceiveAmount, row.TargetCurrency,
            row.FeeAmount, null, row.CreatedAt, row.CompletedAt);
    }

    public async Task<bool> HasCreditedDepositAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => await db.Deposits.AsNoTracking()
            .AnyAsync(d => d.UserId == userId && d.State == DepositState.Credited, cancellationToken);

    private static string NormalizeStatus(string kind, string state) => kind switch
    {
        "deposit" => state switch
        {
            "credited" => "completed",
            "failed" => "failed",
            "reversed" => "reversed",
            "ignored" => "cancelled",
            _ => "pending",
        },
        "deposit_intent" => state == "open" ? "open" : "completed",
        "withdrawal" => state switch
        {
            "completed" => "completed",
            "failed" => "failed",
            "cancelled" => "cancelled",
            _ => "pending",
        },
        "conversion" => state switch
        {
            "completed" => "completed",
            "expired" => "expired",
            _ => "pending",
        },
        _ => state,
    };

    private static void AddParameter(System.Data.Common.DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
