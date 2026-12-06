using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.SaaSPayments.Events;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>El operador cancela solo cobros pendientes que no llegaron al proveedor (NEW-PAY-04, decisión del dueño).</summary>
public sealed class CancelPendingChargeTests
{
    private static readonly Guid Actor = Guid.NewGuid();

    [Theory]
    [InlineData(PaymentStatus.Pending, true)]
    [InlineData(PaymentStatus.Processing, false)]
    [InlineData(PaymentStatus.RequiresAction, false)]
    [InlineData(PaymentStatus.Failed, false)]
    [InlineData(PaymentStatus.Succeeded, false)]
    [InlineData(PaymentStatus.Cancelled, false)]
    public void Only_pending_can_be_cancelled(PaymentStatus status, bool cancellable)
    {
        var payment = OperatorCharges.InState(status);

        var result = payment.CancelPendingByOperator("cancel-1", Actor, DateTime.UtcNow);

        Assert.Equal(cancellable, result.IsSuccess);
        if (cancellable)
        {
            Assert.Equal(PaymentStatus.Cancelled, payment.Status);
            Assert.IsType<SaaSPaymentCancelled>(Assert.Single(payment.DomainEvents));
        }
        else
        {
            Assert.Equal("Payment.InvalidState", result.Error.Code);
            Assert.Equal(status, payment.Status);
        }
    }

    [Fact]
    public void A_charge_already_sent_to_the_provider_is_not_cancelled()
    {
        var payment = OperatorCharges.Pending();
        payment.MarkChargeAttempted(DateTime.UtcNow);

        var result = payment.CancelPendingByOperator("cancel-1", Actor, DateTime.UtcNow);

        Assert.Equal("Payment.InvalidState", result.Error.Code);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    [Fact]
    public void Legal_hold_blocks_the_cancellation()
    {
        var payment = OperatorCharges.Pending();
        payment.SetLegalHold(true, Actor, DateTime.UtcNow);

        Assert.Equal(
            "Payment.LegalHeld",
            payment.CancelPendingByOperator("cancel-1", Actor, DateTime.UtcNow).Error.Code
        );
    }

    [Fact]
    public void Same_key_replays_without_a_second_cancellation()
    {
        var payment = OperatorCharges.Pending();
        Assert.True(payment.CancelPendingByOperator("cancel-1", Actor, DateTime.UtcNow).Value);
        payment.ClearDomainEvents();

        var replay = payment.CancelPendingByOperator("cancel-1", Actor, DateTime.UtcNow);

        Assert.True(replay.IsSuccess);
        Assert.False(replay.Value);
        Assert.Empty(payment.DomainEvents);
    }

    [Fact]
    public async Task Cancel_needs_a_reason()
    {
        var payment = OperatorCharges.Pending();

        var result = await CancelAsync(payment, reason: "short", new CapturingMessageBus());

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
    }

    [Fact]
    public async Task Cancel_saves_and_records_the_operator_action()
    {
        var payment = OperatorCharges.Pending();
        var bus = new CapturingMessageBus();
        var unitOfWork = new FakeUnitOfWork();

        var result = await CancelSaaSPaymentByOperatorHandler.Handle(
            Command(payment, OperatorCharges.Reason),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            new FakePaymentAuditLogWriter(),
            unitOfWork,
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Equal("Cancelled", result.Value.Status);
        Assert.Equal(1, unitOfWork.SaveCalls);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.PaymentCancelled, audit.Action);
        Assert.Equal(payment.TenantId, audit.TargetTenantId);
        Assert.Equal(OperatorCharges.Reason, audit.Reason);
    }

    private static Task<BuildingBlocks.Results.Result<TaxVision.PaymentApp.Application.Admin.Queries.SaaSPaymentAdminDetailResponse>> CancelAsync(
        SaaSPayment payment,
        string reason,
        CapturingMessageBus bus
    ) =>
        CancelSaaSPaymentByOperatorHandler.Handle(
            Command(payment, reason),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

    private static CancelSaaSPaymentByOperatorCommand Command(SaaSPayment payment, string reason) =>
        new(payment.Id, reason, null, "cancel-1", Actor, OperatorStamps.Operator);
}
