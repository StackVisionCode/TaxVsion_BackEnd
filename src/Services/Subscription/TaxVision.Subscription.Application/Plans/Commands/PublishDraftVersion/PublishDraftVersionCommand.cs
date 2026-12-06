using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.Plans.Commands.PublishDraftVersion;

/// <summary>CAT-F2.5 — publica una versión Draft (supersede la publicada anterior si existe) y
/// encola el recálculo masivo para propagar los nuevos entitlements/módulos a los tenants del plan. V2-F6-L06: exige el
/// token vigente de su vista previa.</summary>
public sealed record PublishDraftVersionCommand(
    Guid PlanId,
    Guid VersionId,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null,
    string? PreviewToken = null
);
