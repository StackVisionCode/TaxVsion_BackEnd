using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Queries;
using TaxVision.FinancialInsights.Domain.Imports;

namespace TaxVision.FinancialInsights.Application.Imports.Commands;

/// <summary>
/// D-57 (PB-09): la persona eligió borrar, junto con el estado de cuenta, los movimientos que salieron de él
/// (y su historial). Sin esa elección, borrar el archivo no toca los movimientos.
/// </summary>
public sealed record DeleteFileMovementsCommand(Guid TenantId, Guid UserId, Guid FileId, bool CanViewAllCustomers);

public static class DeleteFileMovementsHandler
{
    public static async Task<Result<FileMovementsView>> Handle(
        DeleteFileMovementsCommand command,
        IFinancialMovementRepository movements,
        IFinancialAccessReader access,
        IUnitOfWork unitOfWork,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        CancellationToken ct
    )
    {
        var groups = await movements.CountByFileAsync(command.TenantId, command.FileId, ct);
        var visible = await FileMovementsAccess.AllVisibleAsync(
            command.TenantId,
            command.UserId,
            groups,
            command.CanViewAllCustomers,
            visibility.Value.Enabled,
            access,
            ct
        );
        if (groups.Count == 0 || !visible)
            return Result.Failure<FileMovementsView>(FinancialInsightsErrors.MovementNotFound);

        var removed = await movements.RemoveByFileAsync(command.TenantId, command.FileId, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(new FileMovementsView(removed));
    }
}
