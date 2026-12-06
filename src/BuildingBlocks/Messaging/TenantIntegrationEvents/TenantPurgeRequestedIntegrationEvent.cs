using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// V2-F5-L09/L10: venció la retención de una oficina cerrada y Tenant pide a cada servicio que borre sus datos. Cada
/// participante (<see cref="ITenantPurgeParticipant"/>) borra solo lo de <see cref="PurgedTenantId"/>, salvo sus
/// excepciones legales (<see cref="TenantPurgeLegalExceptions"/>), y acusa con
/// <see cref="TenantPurgeStepCompletedIntegrationEvent"/>. Un reintento repite el mismo <see cref="PurgeRunId"/> con
/// <see cref="Attempt"/> mayor: el participante debe ser idempotente y volver a acusar.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record TenantPurgeRequestedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "tenant.purge_requested.v1";

    /// <summary>Oficina a purgar (igual a <c>TenantId</c>).</summary>
    public required Guid PurgedTenantId { get; init; }

    /// <summary>Corrida de la saga en Tenant; va de vuelta en el acuse.</summary>
    public required Guid PurgeRunId { get; init; }

    /// <summary>1 la primera vez; sube en cada reintento.</summary>
    public required int Attempt { get; init; }

    public required DateTime ClosedAtUtc { get; init; }
    public required DateTime RequestedAtUtc { get; init; }
}
