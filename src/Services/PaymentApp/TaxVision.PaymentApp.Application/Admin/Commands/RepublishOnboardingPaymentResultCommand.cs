using BuildingBlocks.Messaging.PlatformIntegrationEvents;

namespace TaxVision.PaymentApp.Application.Admin.Commands;

public sealed record RepublishOnboardingPaymentResultCommand(
    Guid SaaSPaymentId,
    PlatformOperatorStamp? Operator = null
);
