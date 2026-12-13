using BuildingBlocks.Common;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Application.Common;

/// <summary>Bandera del acceso de solo exportación de una oficina cerrada (V2-F5-L12). Apagada por defecto.</summary>
public sealed class ClosedTenantExportOptions
{
    public const string SectionName = "ClosedTenantExport";

    public bool Enabled { get; set; }
}

/// <summary>
/// Regla de entrada a una oficina cerrada durante su ventana de exportación (V2-F5-L12). La ventana la fija el
/// agregado <c>Tenant</c> al cerrar y llega aquí por evento. Dentro de ella, y con la bandera encendida, solo entra su
/// TenantAdmin al espacio de trabajo y con la marca de solo exportación; para todos los demás sigue inactiva.
/// </summary>
public sealed class ClosedTenantExportWindow(IOptions<ClosedTenantExportOptions> options)
{
    /// <summary>Largo de la ventana; espejo de <c>Tenant.ExportWindowDays</c> (servicio Tenant). Solo para mostrar el cierre.</summary>
    public const int Days = 90;

    /// <summary>Sin bandera: una oficina cerrada no entra (lo de siempre).</summary>
    public static readonly ClosedTenantExportWindow Disabled = new(Options.Create(new ClosedTenantExportOptions()));

    public bool Enabled => options.Value.Enabled;

    /// <summary>Oficina cerrada con la ventana todavía abierta (la de exportación o la de descarga del portal).</summary>
    public bool IsOpen(Tenant tenant) =>
        Enabled && (tenant.IsExportWindowOpen(DateTime.UtcNow) || tenant.IsPortalDownloadWindowOpen(DateTime.UtcNow));

    /// <summary>¿Este usuario entra solo para exportar? Únicamente el TenantAdmin del espacio de trabajo.</summary>
    public bool IsExportOnly(Tenant tenant, User user, SessionSurface surface) =>
        !tenant.IsActive
        && surface == SessionSurface.Workspace
        && user.ActorType == UserActorType.TenantAdmin
        && Enabled
        && tenant.IsExportWindowOpen(DateTime.UtcNow);

    /// <summary>CP-09 (D-91): ¿el cliente entra al portal solo a descargar? Dentro del plazo de descarga, solo web.</summary>
    public bool IsPortalDownloadOnly(Tenant tenant, User user, SessionSurface surface) =>
        !tenant.IsActive
        && surface == SessionSurface.Workspace
        && user.ActorType == UserActorType.CustomerPortal
        && Enabled
        && tenant.IsPortalDownloadWindowOpen(DateTime.UtcNow);

    /// <summary>Activa: como siempre. Cerrada: solo el acceso de solo exportación o de solo descarga del portal.</summary>
    public bool Admits(Tenant? tenant, User user, SessionSurface surface) =>
        tenant is not null
        && (tenant.IsActive || IsExportOnly(tenant, user, surface) || IsPortalDownloadOnly(tenant, user, surface));
}

/// <summary>Evento de seguridad de la oficina por cada inicio de sesión de solo exportación (V2-F5-L12).</summary>
public static class ClosedTenantExportAudit
{
    public static AuthAuditLog Login(User user, IRequestContext request, ICorrelationContext correlation) =>
        AuthAuditLog.Record(
            user.TenantId,
            user.Id,
            AuthAuditAction.ClosedTenantExportLogin,
            true,
            request.IpAddress,
            request.UserAgent,
            correlation.CorrelationId,
            detailsJson: """{"access":"export_only"}"""
        );
}
