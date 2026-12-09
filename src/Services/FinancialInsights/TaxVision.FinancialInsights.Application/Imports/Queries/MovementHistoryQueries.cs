using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Queries;

/// <summary>Historial de correcciones de un movimiento, del más nuevo al más viejo.</summary>
public sealed record GetMovementHistoryQuery(Guid TenantId, Guid UserId, Guid MovementId, bool CanViewAllCustomers);

public static class GetMovementHistoryHandler
{
    public static async Task<Result<IReadOnlyList<FinancialMovementChangeView>>> Handle(
        GetMovementHistoryQuery query,
        IFinancialMovementRepository movements,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        CancellationToken ct
    )
    {
        var customerId = await movements.FindCustomerIdAsync(query.TenantId, query.MovementId, ct);
        if (customerId is null)
            return Result.Failure<IReadOnlyList<FinancialMovementChangeView>>(FinancialInsightsErrors.MovementNotFound);

        var customer = await ImportAccessRules.FindVisibleCustomerAsync(
            query.TenantId,
            query.UserId,
            customerId.Value,
            query.CanViewAllCustomers,
            visibility.Value.Enabled,
            requireActive: false,
            access,
            ct
        );
        if (customer is null)
            return Result.Failure<IReadOnlyList<FinancialMovementChangeView>>(FinancialInsightsErrors.MovementNotFound);

        return Result.Success(await movements.ListChangesAsync(query.TenantId, query.MovementId, ct));
    }
}
