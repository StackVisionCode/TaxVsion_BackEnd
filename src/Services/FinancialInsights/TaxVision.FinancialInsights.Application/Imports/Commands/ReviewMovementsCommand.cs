using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Commands;

/// <summary>Cambia el estado de revisión de varios movimientos a la vez. O cambian todos o ninguno.</summary>
public sealed record ReviewMovementsCommand(
    Guid TenantId,
    Guid UserId,
    IReadOnlyList<Guid>? MovementIds,
    MovementReviewStatus Status,
    string? Reason,
    bool CanViewAllCustomers
)
{
    public const int MaxMovements = 200;
}

public static class ReviewMovementsHandler
{
    public static async Task<Result<IReadOnlyList<FinancialMovementView>>> Handle(
        ReviewMovementsCommand command,
        IFinancialMovementRepository movements,
        IFinancialAccessReader access,
        IUnitOfWork unitOfWork,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var ids = command.MovementIds;
        if (
            ids is null
            || ids.Count is < 1 or > ReviewMovementsCommand.MaxMovements
            || ids.Contains(Guid.Empty)
            || ids.Distinct().Count() != ids.Count
        )
            return Failure(FinancialInsightsErrors.MovementInvalidSelection);

        var selected = await movements.ListByIdsAsync(command.TenantId, ids, ct);
        if (selected.Count != ids.Count)
            return Failure(FinancialInsightsErrors.MovementNotFound);

        // Un solo movimiento de un cliente no visible detiene todo, igual que si no existiera.
        foreach (var customerId in selected.Select(m => m.CustomerId).Distinct())
        {
            var customer = await ImportAccessRules.FindVisibleCustomerAsync(
                command.TenantId,
                command.UserId,
                customerId,
                command.CanViewAllCustomers,
                visibility.Value.Enabled,
                requireActive: true,
                access,
                ct
            );
            if (customer is null)
                return Failure(FinancialInsightsErrors.MovementNotFound);
        }

        // El motivo que falta se detecta antes de tocar nada: la regla es la misma para todos.
        if (command.Status == MovementReviewStatus.Excluded && string.IsNullOrWhiteSpace(command.Reason))
            return Failure(FinancialInsightsErrors.MovementReasonRequired);

        var nowUtc = clock.GetUtcNow().UtcDateTime;
        foreach (var movement in selected)
        {
            var reviewed = movement.Review(command.Status, command.Reason, command.UserId, nowUtc);
            if (reviewed.IsFailure)
                return Failure(reviewed.Error);
        }

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success<IReadOnlyList<FinancialMovementView>>(
            selected.Select(FinancialMovementView.From).ToArray()
        );
    }

    private static Result<IReadOnlyList<FinancialMovementView>> Failure(Error error) =>
        Result.Failure<IReadOnlyList<FinancialMovementView>>(error);
}
