using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CustomerIntegrationEvents;

/// <summary>
/// PB-07: un administrador pidió "Delete client". Cada servicio anonimiza o borra lo suyo de <see cref="CustomerId"/>
/// (<see cref="ICustomerErasureParticipant"/>) y acusa con <see cref="CustomerErasureStepCompletedIntegrationEvent"/>.
/// Un reintento repite el mismo <see cref="ErasureId"/> con <see cref="Attempt"/> mayor: el participante es idempotente.
/// </summary>
[MessageIdentity(MessageType)]
public sealed record CustomerErasureRequestedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "customer.erasure_requested.v1";

    public required Guid CustomerId { get; init; }

    /// <summary>Corrida del borrado en Customer; vuelve en el acuse.</summary>
    public required Guid ErasureId { get; init; }

    public required Guid RequestedByUserId { get; init; }
    public required DateTime RequestedAtUtc { get; init; }

    /// <summary>1 la primera vez; sube en cada reintento.</summary>
    public int Attempt { get; init; } = 1;

    /// <summary>
    /// D-82: correos del cliente (en minúsculas) que ningún otro cliente vivo usa. Null si Customer ya no los
    /// conoce (reintento o evento anterior).
    /// </summary>
    public IReadOnlyList<string>? CustomerEmails { get; init; }

    /// <summary>D-82: correos del cliente que también usa otro cliente vivo de la oficina (p. ej. cónyuges).</summary>
    public IReadOnlyList<string>? SharedCustomerEmails { get; init; }
}

/// <summary>PB-07: acuse de un servicio en el borrado de un cliente. Sale por outbox con el borrado.</summary>
[MessageIdentity(MessageType)]
public sealed record CustomerErasureStepCompletedIntegrationEvent : IntegrationEvent
{
    public const string MessageType = "customer.erasure_step_completed.v1";

    public required Guid CustomerId { get; init; }
    public required Guid ErasureId { get; init; }

    /// <summary>Carpeta del servicio en src/Services (p. ej. "Billing").</summary>
    public required string Service { get; init; }

    public required DateTime CompletedAtUtc { get; init; }

    /// <summary>Filas que quedaron sin datos personales (se conservan por ley o por integridad).</summary>
    public long AnonymizedRecords { get; init; }

    /// <summary>Filas borradas.</summary>
    public long DeletedRecords { get; init; }

    /// <summary>Archivos borrados del almacén.</summary>
    public int DeletedFiles { get; init; }

    /// <summary>Qué se conservó y por qué (p. ej. "InvoiceAmounts", "LegalHold").</summary>
    public IReadOnlyList<string> Retained { get; init; } = [];
}

/// <summary>
/// PB-07: contrato de un servicio que participa en el borrado de un cliente. Reglas: tocar solo
/// <c>tenantId</c> + <c>customerId</c>; quitar nombre, correo, teléfono, dirección, SSN/ITIN y fecha de nacimiento;
/// borrar archivos, notas, mensajes y extractos; lo que la ley obliga a conservar queda sin datos personales; ser
/// idempotente; respetar el legal hold.
/// </summary>
public interface ICustomerErasureParticipant
{
    /// <summary>Carpeta del servicio en src/Services.</summary>
    string Service { get; }

    Task<CustomerErasureOutcome> EraseAsync(Guid tenantId, Guid customerId, CancellationToken ct);
}

public sealed record CustomerErasureOutcome(
    long AnonymizedRecords,
    long DeletedRecords,
    int DeletedFiles = 0,
    IReadOnlyList<string>? Retained = null
);

public static class CustomerErasureAcknowledgement
{
    /// <summary>Texto que reemplaza el nombre de un cliente borrado.</summary>
    public const string ErasedDisplayName = "Deleted client";

    public static CustomerErasureStepCompletedIntegrationEvent For(
        CustomerErasureRequestedIntegrationEvent request,
        string service,
        CustomerErasureOutcome outcome,
        DateTime completedAtUtc
    )
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(service);
        ArgumentNullException.ThrowIfNull(outcome);

        return new CustomerErasureStepCompletedIntegrationEvent
        {
            TenantId = request.TenantId,
            CorrelationId = request.CorrelationId,
            CustomerId = request.CustomerId,
            ErasureId = request.ErasureId,
            Service = service,
            CompletedAtUtc = completedAtUtc,
            AnonymizedRecords = outcome.AnonymizedRecords,
            DeletedRecords = outcome.DeletedRecords,
            DeletedFiles = outcome.DeletedFiles,
            Retained = outcome.Retained ?? [],
        };
    }
}

/// <summary>
/// PB-07: respuesta de <c>GET internal/customer-erasure/customers/{customerId}/holds</c> (CloudStorage y Signature).
/// La oficina sale del token de servicio.
/// </summary>
public sealed record CustomerErasureHoldsResponse(int LegalHolds, DateTime? LastReturnSignedAtUtc);
