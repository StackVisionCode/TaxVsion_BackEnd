using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Subscription.Domain.Pricing;

namespace TaxVision.Subscription.Application.Catalog.PriceMigrations;

/// <summary>Vista previa de llevar a las oficinas a la edición de precio vigente. <paramref name="Key"/>: Id del add-on o
/// tipo de asiento.</summary>
public sealed record PreviewPriceMigrationQuery(PriceConceptKind Kind, string Key, int NoticeDays);

/// <summary>Confirma la vista previa: token vigente y motivo. El job agenda una oficina por transacción.</summary>
public sealed record StartPriceMigrationCommand(
    PriceConceptKind Kind,
    string Key,
    int NoticeDays,
    string? Reason,
    string? PreviewToken,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record CancelPriceMigrationCommand(
    Guid MigrationId,
    string? Reason,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);

public sealed record GetPriceMigrationQuery(Guid MigrationId);
