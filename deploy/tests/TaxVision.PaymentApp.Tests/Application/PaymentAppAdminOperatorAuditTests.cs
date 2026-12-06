using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>V2-F2-L06: el reenvío del resultado de onboarding y el export de pagos SaaS quedan registrados.</summary>
public sealed class PaymentAppAdminOperatorAuditTests
{
    [Fact]
    public async Task Operator_republish_of_onboarding_result_is_recorded()
    {
        var payment = SucceededOnboardingPayment();
        var bus = new CapturingMessageBus();

        var result = await RepublishOnboardingPaymentResultHandler.Handle(
            new RepublishOnboardingPaymentResultCommand(payment.Id, OperatorStamps.Operator),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.OnboardingResultRepublished, audit.Action);
        Assert.Equal(payment.Id.ToString(), audit.ResourceId);
        Assert.Contains("Succeeded", audit.AfterJson);
    }

    [Fact]
    public async Task Rejected_republish_records_nothing()
    {
        var bus = new CapturingMessageBus();

        var result = await RepublishOnboardingPaymentResultHandler.Handle(
            new RepublishOnboardingPaymentResultCommand(Guid.NewGuid(), OperatorStamps.Operator),
            new FakeSaaSPaymentRepository(),
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Operator_export_is_a_sensitive_read_with_the_row_count()
    {
        var tenantId = Guid.NewGuid();
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var result = await SearchSaaSPaymentsAdminHandler.Handle(
            new SearchSaaSPaymentsAdminQuery(
                tenantId,
                null,
                null,
                null,
                null,
                1,
                5000,
                OperatorStamps.Operator,
                IsExport: true
            ),
            new FakeSaaSPaymentAdminReader { Items = [SucceededOnboardingPayment()], TotalCount = 1 },
            unitOfWork,
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.PaymentsExported, audit.Action);
        Assert.True(audit.IsSensitiveRead);
        Assert.Equal(tenantId, audit.TargetTenantId);
        Assert.Contains("\"rows\":1", audit.AfterJson);
        Assert.Equal(1, unitOfWork.SaveCalls);
    }

    [Fact]
    public async Task Search_without_stamp_records_nothing()
    {
        var bus = new CapturingMessageBus();

        await SearchSaaSPaymentsAdminHandler.Handle(
            new SearchSaaSPaymentsAdminQuery(null, null, null, null, null, 1, 50),
            new FakeSaaSPaymentAdminReader(),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        OperatorStamps.NoAudit(bus.Published);
    }

    private static SaaSPayment SucceededOnboardingPayment()
    {
        var now = DateTime.UtcNow;
        var payment = SaaSPayment
            .CreateForOnboarding(
                Guid.NewGuid(),
                IdempotencyKey.Create($"onboarding-{Guid.NewGuid():N}").Value,
                Money.Create(4900, "USD").Value,
                Guid.NewGuid(),
                PaymentProviderCode.Stripe,
                StatementDescriptor.Create("TAXVISION SAAS").Value,
                now
            )
            .Value;
        payment.MarkProcessing(
            ExternalPaymentReference.Create(PaymentProviderCode.Stripe, $"pi_{Guid.NewGuid():N}").Value,
            "processing",
            null,
            Guid.Empty,
            now
        );
        payment.MarkSucceeded(now, Guid.Empty);
        return payment;
    }
}
