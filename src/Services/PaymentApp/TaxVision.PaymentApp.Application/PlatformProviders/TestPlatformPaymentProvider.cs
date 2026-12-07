using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.PlatformProviders;
using TaxVision.PaymentApp.Domain.ValueObjects;
using Wolverine;

namespace TaxVision.PaymentApp.Application.PlatformProviders;

public sealed record TestPlatformPaymentProviderCommand(
    PaymentProviderCode Code,
    PlatformOperatorStamp? Operator = null
);

public static class TestPlatformPaymentProviderHandler
{
    public static async Task<Result<PlatformProviderConnectionCheck>> Handle(
        TestPlatformPaymentProviderCommand command,
        IPlatformProviderConnectionTester tester,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        if (PlatformPaymentProviderDefinitions.For(command.Code) is null)
            return Result.Failure<PlatformProviderConnectionCheck>(PlatformProviderErrors.NotSupported);

        var check = await tester.TestAsync(command.Code, candidate: null, ct);
        var operatorAudit = PaymentAppOperatorAudit.Build(
            command.Operator,
            PaymentAppOperatorAudit.PlatformProviderTested,
            PaymentAppOperatorAudit.PlatformProviderResource,
            command.Code.ToString(),
            after: new { outcome = check.Outcome.ToString() }
        );
        if (operatorAudit.IsFailure)
            return Result.Failure<PlatformProviderConnectionCheck>(operatorAudit.Error);

        await PaymentAppOperatorAudit.PublishAsync(bus, operatorAudit.Value);
        return Result.Success(check);
    }
}
