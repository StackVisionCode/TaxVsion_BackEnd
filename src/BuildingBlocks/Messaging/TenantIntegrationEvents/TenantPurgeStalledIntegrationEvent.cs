using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// CP-11: la purga de una oficina se estancó (se agotaron los reintentos con servicios sin acuse). Lo publica el job de
/// Tenant una sola vez, en la misma unidad que marca la corrida. Notification avisa a los operadores.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record TenantPurgeStalledIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "tenant.purge_stalled.v1";

    public required Guid OfficeTenantId { get; init; }
    public required Guid PurgeRunId { get; init; }
    public required int Attempts { get; init; }

    /// <summary>Servicios que no confirmaron la purga.</summary>
    public required IReadOnlyList<string> PendingServices { get; init; }

    public required DateTime StalledAtUtc { get; init; }
}
