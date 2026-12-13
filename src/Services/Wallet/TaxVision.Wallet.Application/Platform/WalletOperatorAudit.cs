using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Results;
using Wolverine;

namespace TaxVision.Wallet.Application.Platform;

/// <summary>
/// V2-F2-L06: acciones de operador que Wallet registra en la auditoría de plataforma. Solo con el sello del comando (lo
/// pone la Api para un PlatformAdmin con la auditoría encendida). Se arma antes de guardar y se publica después.
/// </summary>
public static class WalletOperatorAudit
{
    public const string SourceService = "Wallet";
    public const string PriceBookResource = "PriceBookVersion";
    public const string PricesPublished = "wallet.prices_published";

    // V2-F6-L16: wallet de una oficina y ajustes de plataforma.
    public const string WalletResource = "Wallet";
    public const string WalletAdjusted = "wallet.adjusted";

    // F3-02 (PC-15): lecturas sensibles desde la consola.
    public const string WalletViewed = "wallet.viewed";
    public const string LedgerViewed = "wallet.ledger_viewed";
    public const string SummaryViewed = "wallet.summary_viewed";
    public const string WalletFrozen = "wallet.frozen";
    public const string WalletUnfrozen = "wallet.unfrozen";
    public const string PlatformSettingsResource = "WalletPlatformSettings";
    public const string PlatformSettingsUpdated = "wallet.platform_settings_updated";

    public static Result<PlatformOperatorActionRecordedIntegrationEvent?> Build(
        PlatformOperatorStamp? stamp,
        string action,
        string resourceType,
        string resourceId,
        Guid? targetTenantId = null,
        object? after = null,
        string? reason = null,
        bool sensitiveRead = false,
        object? before = null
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
                IsSensitiveRead = sensitiveRead,
            }
        );

    /// <summary>Solo viaja el motivo que cumple <see cref="PlatformReason"/>; el completo queda en la auditoría propia.</summary>
    public static string? ReasonOf(string? reason) =>
        PlatformReason.Create(reason) is { IsSuccess: true } parsed ? parsed.Value.Value : null;

    public static async Task PublishAsync(IMessageBus bus, PlatformOperatorActionRecordedIntegrationEvent? record)
    {
        if (record is not null)
            await bus.PublishAsync(record);
    }
}
