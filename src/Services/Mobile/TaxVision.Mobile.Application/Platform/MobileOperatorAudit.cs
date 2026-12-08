using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform;

/// <summary>
/// V2-F2-L07: acciones de operador que Mobile registra en la auditoría de plataforma. Solo con el sello del comando
/// (lo pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// </summary>
public static class MobileOperatorAudit
{
    public const string SourceService = "Mobile";
    public const string AccessPolicyResource = "MobileAppAccessPolicy";
    public const string AccessPolicyChanged = "mobile.app_access_policy_changed";
    public const string MileageRateResource = "StandardMileageRate";
    public const string MileageRatePublished = "mobile.mileage_rate_published";
    public const string MileageRateCorrected = "mobile.mileage_rate_corrected";
    public const string MileageRateWithdrawn = "mobile.mileage_rate_withdrawn";
    public const string DeductionsRecalculated = "mobile.trip_deductions_recalculated";
    public const string MileagePolicyResource = "MileagePolicy";
    public const string MileagePolicyChanged = "mobile.mileage_policy_changed";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        object? before = null,
        object? after = null,
        string? reason = null
    ) =>
        PlatformOperatorAudit.BuildFor(
            stamp,
            SourceService,
            new PlatformOperatorAction(action, resourceType, resourceId)
            {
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
