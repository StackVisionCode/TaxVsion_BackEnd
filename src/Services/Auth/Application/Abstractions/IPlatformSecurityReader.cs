using BuildingBlocks.Common;
using TaxVision.Auth.Domain.Sessions;

namespace TaxVision.Auth.Application.Abstractions;

public sealed record PlatformSessionRow(
    Guid SessionId,
    Guid TenantId,
    Guid UserId,
    SessionChannel Channel,
    string? DeviceName,
    string? IpAddress,
    DateTime StartedAtUtc,
    DateTime LastSeenAtUtc
);

public sealed record PlatformSecurityEventRow(
    Guid Id,
    Guid TenantId,
    Guid? UserId,
    string Action,
    bool Success,
    string? ActorType,
    string? TargetType,
    Guid? TargetId,
    string? IpAddress,
    DateTime OccurredAtUtc
);

/// <summary>
/// V2-F5-L07: sesiones vivas y eventos de seguridad de todas las oficinas (o de una) para el equipo de Seguridad.
/// Sin filtro ambiental; el tenant, si viene, es explícito.
/// </summary>
public interface IPlatformSecurityReader
{
    Task<PagedResult<PlatformSessionRow>> ListActiveSessionsAsync(
        Guid? tenantId,
        Guid? userId,
        int page,
        int size,
        CancellationToken ct
    );

    Task<PagedResult<PlatformSecurityEventRow>> ListSecurityEventsAsync(
        Guid? tenantId,
        IReadOnlyCollection<string> actions,
        DateTime fromUtc,
        DateTime toUtc,
        int page,
        int size,
        CancellationToken ct
    );
}
