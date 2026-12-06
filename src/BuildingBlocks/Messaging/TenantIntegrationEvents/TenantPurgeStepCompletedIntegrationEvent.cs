using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// V2-F5-L10: acuse de un servicio en la purga de una oficina. Sale por outbox en la misma transacción del borrado.
/// Tenant lo registra en su corrida (idempotente por servicio). Communication (Node) lo publica con el mismo tipo.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record TenantPurgeStepCompletedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "tenant.purge_step_completed.v1";

    /// <summary>Oficina purgada (igual a <c>TenantId</c>).</summary>
    public required Guid PurgedTenantId { get; init; }

    /// <summary>El <c>PurgeRunId</c> de la solicitud.</summary>
    public required Guid PurgeRunId { get; init; }

    /// <summary>Carpeta del servicio en src/Services (p. ej. "Customer").</summary>
    public required string Service { get; init; }

    public required DateTime CompletedAtUtc { get; init; }

    /// <summary>Filas borradas en esta pasada (0 en un reintento sobre datos ya borrados).</summary>
    public long DeletedRecords { get; init; }

    /// <summary>Archivos borrados en CloudStorage por este servicio.</summary>
    public int DeletedFiles { get; init; }

    /// <summary>Códigos de <see cref="TenantPurgeLegalExceptions"/> que el servicio conservó.</summary>
    public IReadOnlyList<string> RetainedLegalExceptions { get; init; } = [];
}
