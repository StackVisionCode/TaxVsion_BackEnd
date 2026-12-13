using TaxVision.FinancialInsights.Application.Imports.Abstractions;

namespace TaxVision.FinancialInsights.Application.Imports;

/// <summary>D-57: los movimientos de un archivo solo se cuentan o borran si se ven todos sus clientes.</summary>
internal static class FileMovementsAccess
{
    public static async Task<bool> AllVisibleAsync(
        Guid tenantId,
        Guid userId,
        IReadOnlyList<FileMovementGroup> groups,
        bool canViewAllCustomers,
        bool visibilityEnabled,
        IFinancialAccessReader access,
        CancellationToken ct
    )
    {
        foreach (var group in groups)
        {
            var customer = await ImportAccessRules.FindVisibleCustomerAsync(
                tenantId,
                userId,
                group.CustomerId,
                canViewAllCustomers,
                visibilityEnabled,
                requireActive: false,
                access,
                ct
            );
            if (customer is null)
                return false;
        }
        return true;
    }
}
