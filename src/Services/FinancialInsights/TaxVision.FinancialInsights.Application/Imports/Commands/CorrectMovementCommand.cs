using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Commands;

/// <summary>
/// Corrige un movimiento. Los importes viajan en el mismo comando, pero solo los envía la ruta que exige
/// el permiso de importes; qué se puede cambiar y cuándo hace falta motivo lo decide el movimiento.
/// </summary>
public sealed record CorrectMovementCommand(
    Guid TenantId,
    Guid UserId,
    Guid MovementId,
    long ExpectedVersion,
    MovementCorrection Correction,
    bool CanViewAllCustomers
);

public static class CorrectMovementHandler
{
    public static async Task<Result<FinancialMovementView>> Handle(
        CorrectMovementCommand command,
        IFinancialMovementRepository movements,
        IFinancialAccessReader access,
        IOfficeCategoryRepository categories,
        IUnitOfWork unitOfWork,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var movement = await movements.GetAsync(command.TenantId, command.MovementId, ct);
        if (movement is null)
            return Result.Failure<FinancialMovementView>(FinancialInsightsErrors.MovementNotFound);

        // Un cliente no visible responde igual que un movimiento inexistente.
        var customer = await ImportAccessRules.FindVisibleCustomerAsync(
            command.TenantId,
            command.UserId,
            movement.CustomerId,
            command.CanViewAllCustomers,
            visibility.Value.Enabled,
            requireActive: true,
            access,
            ct
        );
        if (customer is null)
            return Result.Failure<FinancialMovementView>(FinancialInsightsErrors.MovementNotFound);

        // Las categorías propias solo se consultan cuando se elige una que no está en el catálogo.
        IReadOnlyCollection<string>? officeCategories =
            command.Correction.Category is { } chosen && !MovementCategories.TryGet(chosen, out _)
                ? (await categories.ListAsync(command.TenantId, ct))
                    .Where(c => c.IsActive)
                    .Select(c => c.Name)
                    .ToArray()
                : null;
        var corrected = movement.Correct(
            command.Correction,
            command.ExpectedVersion,
            command.UserId,
            clock.GetUtcNow().UtcDateTime,
            officeCategories
        );
        if (corrected.IsFailure)
            return Result.Failure<FinancialMovementView>(corrected.Error);

        if (corrected.Value)
            await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(FinancialMovementView.From(movement));
    }
}
