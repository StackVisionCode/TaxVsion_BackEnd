using BuildingBlocks.Domain;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Domain;

/// <summary>
/// Un cambio de estado de la oficina (V2-F5-L01). Es parte del agregado <see cref="Tenant"/>: solo lo crea su raíz
/// y nunca se edita. El motivo libre queda aquí; a los demás servicios solo viaja el código.
/// </summary>
public sealed class TenantStatusChange
{
    public const int ReasonCodeMaxLength = 64;
    public const int TicketIdMaxLength = 100;

    private TenantStatusChange() { }

    public Guid Id { get; private set; }
    public Guid TenantId { get; private set; }
    public EnumTenantStatus.TenantStatus FromStatus { get; private set; }
    public EnumTenantStatus.TenantStatus ToStatus { get; private set; }

    /// <summary>Null solo en el PATCH viejo sin motivo (hasta V2-F9-L03).</summary>
    public string? Reason { get; private set; }
    public string? ReasonCode { get; private set; }
    public string? TicketId { get; private set; }

    [UserReference(
        UserReferenceKind.Provenance,
        Note = "Operador de plataforma que cambió el estado; queda como registro histórico."
    )]
    public Guid? ChangedByUserId { get; private set; }

    public DateTime ChangedAtUtc { get; private set; }

    /// <summary>Versión de la oficina después del cambio (la misma del aviso).</summary>
    public long TenantVersion { get; private set; }

    internal static TenantStatusChange Record(
        Tenant tenant,
        EnumTenantStatus.TenantStatus fromStatus,
        string? reason,
        string? reasonCode,
        string? ticketId,
        Guid? changedByUserId,
        DateTime changedAtUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            FromStatus = fromStatus,
            ToStatus = tenant.Status,
            Reason = reason,
            ReasonCode = reasonCode,
            TicketId = ticketId,
            ChangedByUserId = changedByUserId,
            ChangedAtUtc = changedAtUtc,
            TenantVersion = tenant.Version,
        };
}
