using BuildingBlocks.Domain;

namespace TaxVision.Auth.Domain.Sessions.Events;

/// <summary>F3-03 (SP-26): la cuenta abrió sesión desde un navegador y sistema que nunca había usado.</summary>
public sealed record SignedInFromNewDevice(
    Guid TenantId,
    Guid UserId,
    Guid SessionId,
    string? UserAgent,
    string? IpAddress
) : IDomainEvent;
