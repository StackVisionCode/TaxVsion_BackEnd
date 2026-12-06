using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Platform;
using Wolverine;

namespace TaxVision.Subscription.Application.Entitlements.Queries;

/// <summary>Lista acotada (1–500) de excepciones que nunca vencen.</summary>
public static class GetOverridesWithoutExpiryHandler
{
    private const int MaxTake = 500;

    public static async Task<Result<IReadOnlyList<OverrideWithoutExpiryResponse>>> Handle(
        GetOverridesWithoutExpiryQuery query,
        IEntitlementOverridesAcrossTenants overrides,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var take = Math.Clamp(query.Take, 1, MaxTake);
        var items = await overrides.ListWithoutExpiryAsync(take, ct);

        // Lectura sensible de varias oficinas: se registra por outbox.
        var operatorAudit = SubscriptionOperatorAudit.Build(
            query.Operator,
            SubscriptionOperatorAudit.OverridesViewed,
            "TenantEntitlementOverride",
            "overrides-without-expiry",
            after: new { take },
            sensitiveRead: true
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<IReadOnlyList<OverrideWithoutExpiryResponse>>(operatorAudit.Error);
        if (operatorAudit.Value is not null)
        {
            await unitOfWork.SaveChangesAsync(ct);
            await bus.PublishAsync(operatorAudit.Value);
        }

        return Result.Success<IReadOnlyList<OverrideWithoutExpiryResponse>>(
            items
                .Select(item => new OverrideWithoutExpiryResponse(
                    item.TenantId,
                    item.Key,
                    item.ValueType.ToString(),
                    item.Value,
                    item.Reason,
                    item.CreatedBy,
                    item.CreatedAtUtc,
                    item.UpdatedAtUtc
                ))
                .ToArray()
        );
    }
}
