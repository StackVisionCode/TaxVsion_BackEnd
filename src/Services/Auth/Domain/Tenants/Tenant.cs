using BuildingBlocks.Domain;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using BuildingBlocks.TimeZones;

namespace TaxVision.Auth.Domain.Tenants;

public sealed class Tenant : BaseEntity
{
    private Tenant() { }

    public string Name { get; private set; } = default!;
    public string SubDomain { get; private set; } = default!;
    public TenantKind Kind { get; private set; }
    public string DefaultTimeZoneId { get; private set; } = default!;
    public bool IsActive { get; private set; }

    /// <summary>Acceso bloqueado por facturación (suscripción Suspended/Expired) — DISTINTO de
    /// <see cref="IsActive"/> (suspensión admin/seguridad). Lo mueve el ciclo de vida de la suscripción,
    /// no el admin de plataforma, para poder mostrarle al usuario el mensaje correcto ("renueva para
    /// recuperar acceso" vs "cuenta suspendida"). Los gates de login lo consultan.</summary>
    public bool BillingAccessBlocked { get; private set; }

    public string? BillingBlockReason { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    /// <summary>Sello <c>UpdatedAtUtc</c> de Tenant del último renombre / cambio de zona aplicado. Null =
    /// nunca llegó un <c>TenantUpdatedIntegrationEvent</c> (nombre y zona son los del alta).</summary>
    public DateTime? SourceUpdatedAtUtc { get; private set; }

    /// <summary>Última versión de Tenant aplicada por <c>TenantStatusChangedIntegrationEvent</c>.</summary>
    public long? LastStatusVersion { get; private set; }

    /// <summary>Última versión de Tenant aplicada por <c>TenantUpdatedIntegrationEvent</c>. Va aparte de la de estado:
    /// la versión es una sola por oficina y cada aviso trae solo su parte, así que un renombre v6 no invalida un
    /// cambio de estado v5.</summary>
    public long? LastProfileVersion { get; private set; }

    /// <summary>Fin de la ventana de exportación de la oficina cerrada (V2-F5-L12). La fija Tenant al cerrar; null si no
    /// está cerrada o se cerró sin calendario de retención.</summary>
    public DateTime? ExportWindowEndsAtUtc { get; private set; }

    public static Result<Tenant> Register(
        Guid id,
        string name,
        string subDomain,
        TenantKind kind,
        string defaultTimeZoneId
    )
    {
        if (id == Guid.Empty)
        {
            return Result.Failure<Tenant>(new Error("Tenant.Id", "Tenant id is required."));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return Result.Failure<Tenant>(new Error("Tenant.Name", "Tenant name is required."));
        }

        if (string.IsNullOrWhiteSpace(subDomain))
        {
            return Result.Failure<Tenant>(new Error("Tenant.SubDomain", "Tenant subdomain is required."));
        }

        if (!IanaTimeZone.TryNormalize(defaultTimeZoneId, out var normalizedTimeZoneId))
        {
            return Result.Failure<Tenant>(
                new Error("Tenant.DefaultTimeZoneId", "Tenant default time zone must be a valid IANA identifier.")
            );
        }

        return Result.Success(
            new Tenant
            {
                Id = id,
                Name = name.Trim(),
                SubDomain = subDomain.Trim().ToLowerInvariant(),
                Kind = kind,
                DefaultTimeZoneId = normalizedTimeZoneId,
                IsActive = true,
                CreatedAtUtc = DateTime.UtcNow,
            }
        );
    }

    /// <summary>La oficina renombró su subdominio primario (el slug sale de ahí).</summary>
    public void ChangeSubDomain(string subDomain)
    {
        if (!string.IsNullOrWhiteSpace(subDomain))
            SubDomain = subDomain.Trim().ToLowerInvariant();
    }

    public void UpdateFromCreatedEvent(string name, string subDomain, TenantKind kind, string defaultTimeZoneId)
    {
        if (!IanaTimeZone.TryNormalize(defaultTimeZoneId, out var normalizedTimeZoneId))
        {
            throw new ArgumentException(
                "Tenant default time zone must be a valid IANA identifier.",
                nameof(defaultTimeZoneId)
            );
        }

        SubDomain = subDomain.Trim().ToLowerInvariant();
        Kind = kind;
        IsActive = true;

        // Un alta reentregada después de un renombre no pisa el nombre ni la zona más nuevos.
        if (SourceUpdatedAtUtc is not null)
            return;

        Name = name.Trim();
        DefaultTimeZoneId = normalizedTimeZoneId;
    }

    /// <summary>
    /// Renombre / cambio de zona publicado por Tenant (estado completo). Descarta un evento más viejo
    /// que el ya aplicado. Devuelve <c>true</c> si se aplicó.
    /// </summary>
    public bool ApplyTenantUpdate(
        string name,
        string defaultTimeZoneId,
        DateTime sourceUpdatedAtUtc,
        long? tenantVersion = null
    )
    {
        // Sin versión (mensaje viejo) ordena el reloj.
        if (tenantVersion is null && SourceUpdatedAtUtc is { } applied && sourceUpdatedAtUtc < applied)
            return false;

        if (tenantVersion <= LastProfileVersion)
            return false;

        if (string.IsNullOrWhiteSpace(name) || !IanaTimeZone.TryNormalize(defaultTimeZoneId, out var normalized))
            return false;

        Name = name.Trim();
        DefaultTimeZoneId = normalized;
        SourceUpdatedAtUtc = sourceUpdatedAtUtc;
        LastProfileVersion = tenantVersion ?? LastProfileVersion;
        return true;
    }

    /// <summary>Descarta un aviso de estado igual o más viejo que el aplicado. Sin versión (mensaje viejo) pasa.</summary>
    public bool AcceptStatusVersion(long? tenantVersion)
    {
        if (tenantVersion <= LastStatusVersion)
            return false;

        LastStatusVersion = tenantVersion ?? LastStatusVersion;
        return true;
    }

    public void Deactivate() => IsActive = false;

    public void Activate() => IsActive = true;

    public void SetActive(bool isActive) => IsActive = isActive;

    /// <summary>Copia la ventana que trae el aviso de estado. Una oficina activa no tiene ventana.</summary>
    public void SetExportWindow(DateTime? endsAtUtc)
    {
        ExportWindowEndsAtUtc = endsAtUtc;
        if (endsAtUtc is null)
            ExportWindowExtendedUntilUtc = null;
    }

    /// <summary>Cerrada y todavía dentro de su ventana de exportación. Un pedido sin responder la congela.</summary>
    public bool IsExportWindowOpen(DateTime nowUtc) =>
        !IsActive
        && EffectiveExportWindowEndsAtUtc is { } endsAt
        && (ExportRequestPendingSinceUtc is not null || nowUtc < endsAt);

    /// <summary>Desde cuándo espera respuesta el pedido de exportación de la oficina; null si no hay uno pendiente.</summary>
    public DateTime? ExportRequestPendingSinceUtc { get; private set; }

    /// <summary>Hasta cuándo TaxOffix liberó las descargas; null si nunca.</summary>
    public DateTime? ExportReleasedUntilUtc { get; private set; }

    /// <summary>Fin de la ventana corrido por el tiempo que TaxOffix tardó en responder. Va aparte porque el aviso de
    /// estado de Tenant reescribe <see cref="ExportWindowEndsAtUtc"/>.</summary>
    public DateTime? ExportWindowExtendedUntilUtc { get; private set; }

    /// <summary>Fin real de la ventana de la oficina cerrada.</summary>
    public DateTime? EffectiveExportWindowEndsAtUtc =>
        ExportWindowEndsAtUtc is { } endsAt && ExportWindowExtendedUntilUtc is { } extended && extended > endsAt
            ? extended
            : ExportWindowEndsAtUtc;

    public bool IsExportReleased(DateTime nowUtc) => ExportReleasedUntilUtc is { } until && nowUtc < until;

    public void MarkExportRequested(DateTime nowUtc) => ExportRequestPendingSinceUtc = nowUtc;

    /// <summary>
    /// El pedido se respondió o ya no hace falta. Con la oficina cerrada, la ventana recupera los días de espera y nunca
    /// termina antes que la liberación.
    /// </summary>
    public void ResolveExportRequest(DateTime? releasedUntilUtc, DateTime closedSinceUtc, DateTime nowUtc)
    {
        if (
            !IsActive
            && EffectiveExportWindowEndsAtUtc is { } endsAt
            && ExportRequestPendingSinceUtc is { } pendingSince
        )
        {
            // Si pidió antes del cierre, solo cuenta la espera desde que la ventana empezó.
            var waitedFrom = pendingSince > closedSinceUtc ? pendingSince : closedSinceUtc;
            var extended = nowUtc > waitedFrom ? endsAt + (nowUtc - waitedFrom) : endsAt;
            ExportWindowExtendedUntilUtc = releasedUntilUtc > extended ? releasedUntilUtc : extended;
        }

        ExportRequestPendingSinceUtc = null;
        ExportReleasedUntilUtc = releasedUntilUtc;
    }

    /// <summary>CP-09 (D-91): fin del plazo de descarga de sus clientes del portal. Lo fija Auth al recibir el cierre.</summary>
    public DateTime? PortalDownloadEndsAtUtc { get; private set; }

    public void SetPortalDownloadWindow(DateTime? endsAtUtc) => PortalDownloadEndsAtUtc = endsAtUtc;

    /// <summary>Cerrada y todavía dentro del plazo de descarga del portal.</summary>
    public bool IsPortalDownloadWindowOpen(DateTime nowUtc) =>
        !IsActive && PortalDownloadEndsAtUtc is { } endsAt && nowUtc < endsAt;

    /// <summary>Marca/limpia el bloqueo de acceso por facturación. Idempotente.</summary>
    public void SetBillingAccess(bool blocked, string? reason)
    {
        BillingAccessBlocked = blocked;
        BillingBlockReason = blocked ? reason : null;
    }
}
