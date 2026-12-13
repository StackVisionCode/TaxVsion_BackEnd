using BuildingBlocks.Common;
using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>SP-37: la política de alertas (una fila) y las alertas registradas.</summary>
public interface ISecurityAlertStore
{
    /// <summary>Null = todavía no se guardó: rigen los valores por defecto.</summary>
    Task<SecurityAlertPolicy?> GetPolicyAsync(CancellationToken ct = default);

    Task AddPolicyAsync(SecurityAlertPolicy policy, CancellationToken ct = default);

    Task<bool> ExistsAsync(string dedupeKey, CancellationToken ct = default);

    /// <summary>Ya hubo una alerta del mismo tipo y sujeto desde <paramref name="sinceUtc"/>.</summary>
    Task<bool> RaisedSinceAsync(string kind, string subjectKey, DateTime sinceUtc, CancellationToken ct = default);

    Task AddAsync(PlatformSecurityAlert alert, CancellationToken ct = default);

    Task<PagedResult<PlatformSecurityAlert>> ListAsync(
        string? kind,
        DateTime fromUtc,
        DateTime toUtc,
        int page,
        int size,
        CancellationToken ct = default
    );
}

/// <summary>Cuántas veces pasó algo a un sujeto (cuenta o IP) en la ventana.</summary>
public sealed record SecuritySubjectCount(Guid? TenantId, Guid? UserId, string? IpAddress, int Count);

/// <summary>Cambio de roles de una cuenta, con los roles del cambio anterior si lo hubo.</summary>
public sealed record SecurityRoleChange(
    Guid AuditId,
    Guid TenantId,
    Guid TargetUserId,
    IReadOnlyList<string> Roles,
    IReadOnlyList<string>? PreviousRoles
);

/// <summary>Un hecho de la auditoría de Auth sobre una cuenta (dueño nuevo, administrador restaurado).</summary>
public sealed record SecurityAuditFact(Guid AuditId, Guid TenantId, Guid? UserId);

/// <summary>Pedido de soporte de identidad (reset de MFA o cambio de dueño) registrado o aplicado.</summary>
public sealed record SecuritySupportAction(Guid RequestId, Guid TenantId, Guid TargetUserId, string Kind, bool Applied);

/// <summary>SP-37: lo que el barrido lee de la auditoría de Auth y de la señal de accesos denegados.</summary>
public interface ISecurityAlertSignals
{
    Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByAccountAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    );

    Task<IReadOnlyList<SecuritySubjectCount>> FailedSignInsByIpAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    );

    Task<IReadOnlyList<SecuritySubjectCount>> AccessDeniedByUserAsync(
        DateTime sinceUtc,
        int minimum,
        CancellationToken ct
    );

    Task<IReadOnlyList<SecurityRoleChange>> RoleChangesAsync(DateTime sinceUtc, CancellationToken ct);

    Task<IReadOnlyList<SecurityAuditFact>> OwnershipTransfersAcceptedAsync(DateTime sinceUtc, CancellationToken ct);

    Task<IReadOnlyList<SecurityAuditFact>> AdminsRestoredAsync(DateTime sinceUtc, CancellationToken ct);

    Task<IReadOnlyList<SecuritySupportAction>> SupportActionsAsync(DateTime sinceUtc, CancellationToken ct);
}
