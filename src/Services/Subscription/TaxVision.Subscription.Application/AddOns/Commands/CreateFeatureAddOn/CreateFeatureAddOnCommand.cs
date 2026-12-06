using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.Subscription.Application.AddOns.Commands.CreateFeatureAddOn;

/// <summary>
/// F8: el PlatformAdmin da de alta un add-on que enciende una feature del registro (regla Or), con textos en/es y
/// precios. Nace en borrador: se vende al publicarlo.
/// </summary>
public sealed record CreateFeatureAddOnCommand(
    string Code,
    string EntitlementKey,
    string EnName,
    string EnDescription,
    string EsName,
    string EsDescription,
    decimal MonthlyUsd,
    decimal YearlyUsd,
    string? MutexGroup,
    Guid ActorUserId,
    PlatformOperatorStamp? Operator = null
);
