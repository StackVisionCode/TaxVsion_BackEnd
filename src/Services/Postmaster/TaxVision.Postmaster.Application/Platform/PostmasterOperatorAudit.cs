using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Postmaster.Application.Platform;

/// <summary>
/// V2-F2-L09: acciones de operador que Postmaster registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// Nunca lleva contraseñas, API keys, usuario SMTP ni remitentes.
/// </summary>
public static class PostmasterOperatorAudit
{
    public const string SourceService = "Postmaster";
    public const string SystemProviderResource = "SystemEmailProvider";
    public const string SystemProviderConfigured = "postmaster.system_provider_configured";

    // V2-F8-L06: el recurso se identifica con la dirección enmascarada.
    public const string SuppressionResource = "SuppressionListEntry";
    public const string BounceSuppressionLifted = "postmaster.bounce_suppression_lifted";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        Guid? targetTenantId = null,
        string? reason = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
                TargetTenantId = targetTenantId,
                Before = before,
                After = after,
                Reason = ReasonOf(reason),
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
