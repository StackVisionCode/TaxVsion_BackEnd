using BuildingBlocks.Results;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Domain.Projections;

namespace TaxVision.FinancialInsights.Application.Imports;

/// <summary>Reglas de acceso compartidas por los handlers, todas sobre proyecciones locales.</summary>
internal static class ImportAccessRules
{
    /// <summary>Oficina activa y plan con los módulos pedidos. Sin fila de oficina se considera activa.</summary>
    public static async Task<Result> EnsureTenantCanImportAsync(
        Guid tenantId,
        IFinancialAccessReader access,
        TenantEntitlementsResolver entitlements,
        IReadOnlyCollection<string> modules,
        CancellationToken ct
    )
    {
        if (await access.FindTenantAsync(tenantId, ct) is { IsActive: false })
            return Result.Failure(FinancialInsightsErrors.TenantInactive);

        var plan = await entitlements.GetOrPullAsync(tenantId, ct);
        if (plan is null)
            return Result.Failure(FinancialInsightsErrors.EntitlementsUnavailable);
        return modules.All(plan.HasModule)
            ? Result.Success()
            : Result.Failure(FinancialInsightsErrors.ModuleUnavailable);
    }

    /// <summary>
    /// El staff ve al cliente si existe en el directorio y, con la visibilidad encendida y sin
    /// customers.view_all, si lo tiene asignado. Para escribir además debe estar activo.
    /// </summary>
    public static async Task<CustomerDirectoryProjection?> FindVisibleCustomerAsync(
        Guid tenantId,
        Guid userId,
        Guid customerId,
        bool canViewAllCustomers,
        bool visibilityEnabled,
        bool requireActive,
        IFinancialAccessReader access,
        CancellationToken ct
    )
    {
        var customer = await access.FindCustomerAsync(tenantId, customerId, ct);
        if (customer is null || (requireActive && !customer.IsActive))
            return null;
        if (
            visibilityEnabled
            && !canViewAllCustomers
            && !await access.IsCustomerAssignedAsync(tenantId, customerId, userId, ct)
        )
            return null;
        return customer;
    }

    /// <summary>Consulta cada archivo; devuelve el primer error o el estado de todos.</summary>
    public static async Task<Result<Dictionary<Guid, ImportFileCheck>>> CheckFilesAsync(
        IReadOnlyCollection<Guid> fileIds,
        Guid customerId,
        bool allowPendingScan,
        IImportFileGateway files,
        CancellationToken ct
    )
    {
        var states = new Dictionary<Guid, ImportFileCheck>();
        foreach (var fileId in fileIds)
        {
            var check = await files.CheckAsync(fileId, customerId, ct);
            var state = check.State;
            if (state == ImportFileState.Unavailable)
                return Result.Failure<Dictionary<Guid, ImportFileCheck>>(FinancialInsightsErrors.FileStatusUnavailable);
            if (state == ImportFileState.Ineligible || (state == ImportFileState.AwaitingScan && !allowPendingScan))
                return Result.Failure<Dictionary<Guid, ImportFileCheck>>(
                    FinancialInsightsErrors.FileNotEligible(fileId)
                );
            states[fileId] = check with { ContentHash = ImportDocument.NormalizeHash(check.ContentHash) };
        }
        return Result.Success(states);
    }

    /// <summary>
    /// El mismo contenido dos veces en la petición, o uno que el cliente ya tiene importado. Un archivo sin hash
    /// conocido no se compara.
    /// </summary>
    public static async Task<bool> RepeatsContentAsync(
        Guid tenantId,
        Guid customerId,
        IEnumerable<ImportFileCheck> files,
        IImportBatchRepository batches,
        CancellationToken ct
    )
    {
        var hashes = files.Select(f => f.ContentHash).OfType<string>().ToArray();
        if (hashes.Length == 0)
            return false;
        return hashes.Distinct().Count() != hashes.Length
            || await batches.HoldsContentAsync(tenantId, customerId, hashes, null, ct);
    }

    /// <summary>
    /// El escaneo terminó bien: el archivo queda listo, o rechazado si el cliente ya tiene ese mismo contenido.
    /// </summary>
    public static async Task<Result> AcceptScannedFileAsync(
        ImportBatch batch,
        Guid fileId,
        string? contentHash,
        IImportBatchRepository batches,
        CancellationToken ct
    )
    {
        var hash = ImportDocument.NormalizeHash(contentHash);
        if (
            hash is not null
            && (
                batch.HoldsContent(hash, fileId)
                || await batches.HoldsContentAsync(batch.TenantId, batch.CustomerId, [hash], fileId, ct)
            )
        )
            return batch.RejectFile(fileId, ImportDocument.DuplicateFileReason);
        return batch.MarkFileReady(fileId, hash);
    }
}
