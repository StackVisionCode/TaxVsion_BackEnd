namespace BuildingBlocks.Messaging.TenantIntegrationEvents;

/// <summary>
/// V2-F5-L10: contrato de un servicio que participa en la purga de una oficina cerrada. El consumidor de
/// <see cref="TenantPurgeRequestedIntegrationEvent"/> llama a <see cref="PurgeAsync"/> y publica el acuse
/// (<see cref="TenantPurgeAcknowledgement.For"/>) en la misma transacción, por outbox.
/// <para>Reglas: borrar solo <c>tenantId</c>; conservar solo lo de <see cref="TenantPurgeLegalExceptions"/> del
/// servicio; ser idempotente (una segunda solicitud no falla y vuelve a acusar); los archivos en CloudStorage los borra
/// su servicio dueño.</para>
/// </summary>
public interface ITenantPurgeParticipant
{
    /// <summary>Carpeta del servicio en src/Services (p. ej. "Customer").</summary>
    string Service { get; }

    Task<TenantPurgeOutcome> PurgeAsync(Guid tenantId, CancellationToken ct);
}

/// <summary>Lo que borró el participante y qué conservó por ley.</summary>
public sealed record TenantPurgeOutcome(
    long DeletedRecords,
    int DeletedFiles = 0,
    IReadOnlyList<string>? RetainedLegalExceptions = null
);

public static class TenantPurgeAcknowledgement
{
    /// <summary>El acuse de un participante para la solicitud recibida.</summary>
    public static TenantPurgeStepCompletedIntegrationEvent For(
        TenantPurgeRequestedIntegrationEvent request,
        string service,
        TenantPurgeOutcome outcome,
        DateTime completedAtUtc
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentNullException.ThrowIfNull(outcome);

        return new TenantPurgeStepCompletedIntegrationEvent
        {
            TenantId = request.PurgedTenantId,
            CorrelationId = request.CorrelationId,
            PurgedTenantId = request.PurgedTenantId,
            PurgeRunId = request.PurgeRunId,
            Service = service,
            CompletedAtUtc = completedAtUtc,
            DeletedRecords = outcome.DeletedRecords,
            DeletedFiles = outcome.DeletedFiles,
            RetainedLegalExceptions = outcome.RetainedLegalExceptions ?? [],
        };
    }
}
