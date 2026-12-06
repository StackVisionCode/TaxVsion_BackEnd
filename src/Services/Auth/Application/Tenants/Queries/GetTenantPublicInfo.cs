using BuildingBlocks.Results;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Application.Tenants.Queries;

/// <summary>
/// Fase A4 — datos públicos mínimos de un tenant ya resuelto por Host. El branding NO vive en Auth:
/// el front lo pide al servicio Tenant (endpoint público de TenantBrands), que es su owner (DDD).
/// </summary>
public sealed record TenantResolutionResponse(Guid TenantId, string Name, string Status);

/// <param name="ExportWindowOnly">V2-F5-L12: el host lo resolvió como oficina cerrada con la ventana abierta.</param>
public sealed record GetTenantPublicInfoQuery(Guid TenantId, bool ExportWindowOnly = false);

public static class GetTenantPublicInfoHandler
{
    public static async Task<Result<TenantResolutionResponse>> Handle(
        GetTenantPublicInfoQuery query,
        ITenantRegistry tenants,
        CancellationToken ct
    )
    {
        var tenant = await tenants.GetByIdAsync(query.TenantId, ct);
        if (tenant is null || (!tenant.IsActive && !query.ExportWindowOnly))
            return Result.Failure<TenantResolutionResponse>(new Error("Tenant.NotFound", "Tenant not found."));

        // El Gateway necesita resolver el host para dejar pasar las exportaciones; el front ve que solo exporta.
        if (!tenant.IsActive)
            return Result.Success(new TenantResolutionResponse(tenant.Id, tenant.Name, "ExportOnly"));

        return Result.Success(new TenantResolutionResponse(tenant.Id, tenant.Name, "Active"));
    }
}
