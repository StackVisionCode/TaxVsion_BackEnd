namespace TaxVision.Tenant.Application.Tenants.Platform;

/// <summary>
/// Lecturas de la consola sobre las oficinas (V2-F5). Solo oficinas de clientes: la de plataforma no aparece y por id
/// responde como inexistente.
/// </summary>
public interface IPlatformTenantReader
{
    /// <summary>Página del directorio con el total; el filtro ya viene validado.</summary>
    Task<PlatformTenantPage> ListAsync(
        PlatformTenantFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    );

    /// <summary>Hasta <paramref name="take"/> oficinas con el mismo filtro y orden, para la exportación.</summary>
    Task<IReadOnlyList<PlatformTenantListItem>> ListForExportAsync(
        PlatformTenantFilter filter,
        int take,
        CancellationToken ct = default
    );

    /// <summary>Si existe una oficina de cliente con ese id.</summary>
    Task<bool> ExistsAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Cabecera de la ficha (V2-F5-L04); null si la oficina no existe.</summary>
    Task<PlatformTenantDetail?> GetDetailAsync(Guid tenantId, CancellationToken ct = default);

    /// <summary>Historial de estados, del más reciente al más viejo; null si la oficina no existe.</summary>
    Task<IReadOnlyList<TenantStatusChangeResponse>?> GetStatusHistoryAsync(
        Guid tenantId,
        int take,
        CancellationToken ct = default
    );
}
