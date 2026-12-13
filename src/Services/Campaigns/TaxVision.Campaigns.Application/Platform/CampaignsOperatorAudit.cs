using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Campaigns.Application.Platform;

/// <summary>
/// V2-F2-L09: acciones de operador que Campaigns registra en la auditoría de plataforma (política de Push e In-App y
/// control del canal de una oficina). Solo con el sello del comando. Se arma antes de guardar y se publica después.
/// </summary>
public static class CampaignsOperatorAudit
{
    public const string SourceService = "Campaigns";
    public const string FreeChannelPolicyResource = "FreeChannelPolicy";
    public const string ChannelControlResource = "CampaignChannelControl";
    public const string FreeChannelPolicyChanged = "campaigns.free_channel_policy_changed";
    public const string ChannelControlChanged = "campaigns.channel_control_changed";
    public const string MarketingConsentPolicyResource = "MarketingConsentPolicy";
    public const string MarketingConsentPolicyChanged = "campaigns.marketing_consent_policy_changed";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        string? reason = null,
        Guid? targetTenantId = null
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

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en el historial propio.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
