namespace TaxVision.Auth.Api.Common;

/// <summary>
/// Tenant candidato resuelto desde el Host de la request (Fase A3), poblado por
/// TenantHostResolutionMiddleware. Es solo informativo: el TenantId autoritativo para
/// requests autenticadas sigue saliendo del claim "tenant_id" del JWT, nunca de este
/// candidato. No confundir con BuildingBlocks.Web.Tenancy.ITenantContext — ese es el
/// tenant autoritativo propagado vía X-Tenant-Id entre servicios ya autenticados; este
/// es solo la señal previa a autenticación que aporta el Host.
/// </summary>
public interface IResolvedTenantContext
{
    Guid? ResolvedTenantId { get; }

    /// <summary>V2-F5-L12: el host es de una oficina cerrada con la ventana de exportación abierta.</summary>
    bool ExportWindowOnly => false;

    void SetResolvedTenant(Guid tenantId);

    void SetExportWindowTenant(Guid tenantId) => SetResolvedTenant(tenantId);
}

public sealed class ResolvedTenantContext : IResolvedTenantContext
{
    public Guid? ResolvedTenantId { get; private set; }

    public bool ExportWindowOnly { get; private set; }

    public void SetResolvedTenant(Guid tenantId) => ResolvedTenantId = tenantId;

    public void SetExportWindowTenant(Guid tenantId)
    {
        ResolvedTenantId = tenantId;
        ExportWindowOnly = true;
    }
}
