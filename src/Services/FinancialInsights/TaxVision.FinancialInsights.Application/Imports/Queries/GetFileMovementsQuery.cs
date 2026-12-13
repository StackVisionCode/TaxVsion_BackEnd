using Microsoft.Extensions.Options;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;

namespace TaxVision.FinancialInsights.Application.Imports.Queries;

/// <summary>D-57 (PB-09): cuántos movimientos salieron de un archivo, para preguntar antes de borrarlo.</summary>
public sealed record GetFileMovementsQuery(Guid TenantId, Guid UserId, Guid FileId, bool CanViewAllCustomers);

public sealed record FileMovementsView(int MovementCount);

public static class GetFileMovementsHandler
{
    public static async Task<FileMovementsView> Handle(
        GetFileMovementsQuery query,
        IFinancialMovementRepository movements,
        IFinancialAccessReader access,
        IOptions<FinancialCustomerVisibilityOptions> visibility,
        CancellationToken ct
    )
    {
        var groups = await movements.CountByFileAsync(query.TenantId, query.FileId, ct);
        // Si algún cliente no es visible, se responde como si no hubiera movimientos.
        var visible = await FileMovementsAccess.AllVisibleAsync(
            query.TenantId,
            query.UserId,
            groups,
            query.CanViewAllCustomers,
            visibility.Value.Enabled,
            access,
            ct
        );
        return new FileMovementsView(visible ? groups.Sum(group => group.Count) : 0);
    }
}
