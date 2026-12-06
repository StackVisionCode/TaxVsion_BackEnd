using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Customer.Application.Platform;

/// <summary>
/// V2-F5-L06: lo que el operador hace en Customer queda en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida). Nunca datos de clientes: solo conteos.
/// </summary>
public static class CustomerOperatorAudit
{
    public const string SourceService = "Customer";

    public const string RevealAuditResource = "CustomerRevealAudit";

    /// <summary>Lectura sensible: la auditoría de revelados y exportaciones de una oficina.</summary>
    public const string RevealAuditRead = "customer.reveal_audit.read";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> BuildSensitiveRead(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        Guid targetTenantId,
        object? after = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, targetTenantId.ToString("D"))
            {
                TargetTenantId = targetTenantId,
                After = after,
                IsSensitiveRead = true,
            }
        );

    /// <summary>Publica por el bus del handler (outbox).</summary>
    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
