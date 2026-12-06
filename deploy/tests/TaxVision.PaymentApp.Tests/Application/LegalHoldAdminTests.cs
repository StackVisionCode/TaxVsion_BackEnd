using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>Retención legal del cobro (NEW-PAY-06): con motivo y registro del operador; el valor se fija, no se alterna.</summary>
public sealed class LegalHoldAdminTests
{
    [Fact]
    public async Task Sets_the_hold_and_records_the_operator_action()
    {
        var payment = OperatorCharges.Succeeded();
        var bus = new CapturingMessageBus();

        var result = await SetAsync(payment, true, OperatorCharges.Reason, bus);

        Assert.True(result.IsSuccess);
        Assert.True(payment.IsLegalHeld);
        Assert.True(result.Value.LegalHold);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.LegalHoldChanged, audit.Action);
        Assert.Equal(payment.TenantId, audit.TargetTenantId);
    }

    [Fact]
    public async Task Setting_the_same_value_twice_keeps_it()
    {
        var payment = OperatorCharges.Succeeded();

        await SetAsync(payment, true, OperatorCharges.Reason, new CapturingMessageBus());
        var again = await SetAsync(payment, true, OperatorCharges.Reason, new CapturingMessageBus());

        Assert.True(again.IsSuccess);
        Assert.True(payment.IsLegalHeld);
    }

    [Fact]
    public async Task Needs_a_reason()
    {
        var payment = OperatorCharges.Succeeded();

        var result = await SetAsync(payment, true, "short", new CapturingMessageBus());

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.False(payment.IsLegalHeld);
    }

    [Fact]
    public async Task Rejects_a_malformed_ticket()
    {
        var payment = OperatorCharges.Succeeded();

        var result = await SetSaaSPaymentLegalHoldHandler.Handle(
            new SetSaaSPaymentLegalHoldCommand(
                payment.Id,
                true,
                OperatorCharges.Reason,
                "<script>",
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("Platform.TicketIdInvalid", result.Error.Code);
    }

    private static Task<BuildingBlocks.Results.Result<TaxVision.PaymentApp.Application.Admin.Queries.SaaSPaymentAdminDetailResponse>> SetAsync(
        TaxVision.PaymentApp.Domain.SaaSPayments.SaaSPayment payment,
        bool enabled,
        string reason,
        CapturingMessageBus bus
    ) =>
        SetSaaSPaymentLegalHoldHandler.Handle(
            new SetSaaSPaymentLegalHoldCommand(
                payment.Id,
                enabled,
                reason,
                "INC-42",
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );
}
