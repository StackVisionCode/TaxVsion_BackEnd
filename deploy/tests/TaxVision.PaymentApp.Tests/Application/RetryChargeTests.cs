using BuildingBlocks.Results;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Application.SaaSPayments.Commands.ExecuteSaaSPaymentCharge;
using TaxVision.PaymentApp.Domain.ProviderCustomers;
using TaxVision.PaymentApp.Domain.SaaSPayments;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

/// <summary>
/// Reintento del operador (NEW-PAY-05): solo cobros fallidos o pendientes, mismo monto, método por defecto de la
/// oficina, con motivo e idempotencia. Nunca llama al proveedor aquí: deja el comando de cobro en el outbox.
/// </summary>
public sealed class RetryChargeTests
{
    private static readonly Guid Actor = Guid.NewGuid();
    private readonly Guid _tenantId = Guid.NewGuid();

    [Fact]
    public async Task Is_idempotent()
    {
        var payment = OperatorCharges.Failed(tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var first = await RetryAsync(payment, bus, "retry-1");
        // Simula que el cobro ya salió hacia el proveedor antes de repetir la petición.
        payment.MarkChargeAttempted(DateTime.UtcNow);
        var second = await RetryAsync(payment, bus, "retry-1");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Single(bus.Published.OfType<ExecuteSaaSPaymentChargeCommand>());
        Assert.Single(
            bus.Published.OfType<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
        );
    }

    [Fact]
    public async Task Charges_the_same_amount_with_the_default_method()
    {
        var payment = OperatorCharges.Failed(tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var result = await RetryAsync(payment, bus, "retry-1");

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(2900, payment.Amount.AmountCents);
        var charge = Assert.Single(bus.Published.OfType<ExecuteSaaSPaymentChargeCommand>());
        Assert.Equal(payment.Id, charge.SaaSPaymentId);
        Assert.Equal("pm_default", charge.MethodReference);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.RetryRequested, audit.Action);
        Assert.Equal(_tenantId, audit.TargetTenantId);
    }

    [Theory]
    [InlineData(PaymentStatus.Pending, true)]
    [InlineData(PaymentStatus.Failed, true)]
    [InlineData(PaymentStatus.Processing, false)]
    [InlineData(PaymentStatus.RequiresAction, false)]
    [InlineData(PaymentStatus.Succeeded, false)]
    [InlineData(PaymentStatus.Cancelled, false)]
    public void Only_failed_or_pending_charges_are_retried(PaymentStatus status, bool retryable)
    {
        var payment = OperatorCharges.InState(status);

        var result = payment.PrepareForOperatorRetry("retry-1", Actor, DateTime.UtcNow);

        Assert.Equal(retryable, result.IsSuccess);
        if (!retryable)
            Assert.Equal("Payment.InvalidState", result.Error.Code);
    }

    [Fact]
    public void Types_without_dunning_are_not_retried()
    {
        var payment = OperatorCharges.Failed(type: SaaSPaymentType.PlanChangeCharge);

        Assert.Equal(
            "Payment.NoDunningForType",
            payment.PrepareForOperatorRetry("retry-1", Actor, DateTime.UtcNow).Error.Code
        );
    }

    [Fact]
    public void Permanent_failures_are_not_retried()
    {
        var payment = OperatorCharges.Failed(failureCode: "PayPal.Authorize.NotImplemented");

        Assert.Equal(
            "Payment.PermanentFailure",
            payment.PrepareForOperatorRetry("retry-1", Actor, DateTime.UtcNow).Error.Code
        );
    }

    [Fact]
    public void Legal_hold_blocks_the_retry()
    {
        var payment = OperatorCharges.Failed();
        payment.SetLegalHold(true, Actor, DateTime.UtcNow);

        Assert.Equal(
            "Payment.LegalHeld",
            payment.PrepareForOperatorRetry("retry-1", Actor, DateTime.UtcNow).Error.Code
        );
    }

    [Fact]
    public async Task Retry_needs_a_reason_and_never_charges_without_one()
    {
        var payment = OperatorCharges.Failed(tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var result = await RetryAsync(payment, bus, "retry-1", reason: "short");

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Missing_method_failure_is_retried_once_the_office_sets_a_new_default()
    {
        var payment = OperatorCharges.Failed(DunningPolicy.MissingPaymentMethodCode, tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var result = await RetryAsync(payment, bus, "retry-1", defaultSinceUtc: DateTime.UtcNow.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(PaymentStatus.Pending, payment.Status);
        Assert.Equal(2900, payment.Amount.AmountCents);
        Assert.Single(bus.Published.OfType<ExecuteSaaSPaymentChargeCommand>());
        Assert.Equal(PaymentAppOperatorAudit.RetryRequested, OperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task Missing_method_failure_with_the_same_default_is_explained()
    {
        var payment = OperatorCharges.Failed(DunningPolicy.MissingPaymentMethodCode, tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var result = await RetryAsync(payment, bus, "retry-1", defaultSinceUtc: DateTime.UtcNow.AddHours(-1));

        Assert.Equal("Payment.RetryRequiresNewPaymentMethod", result.Error.Code);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Missing_method_failure_without_any_method_is_explained()
    {
        var payment = OperatorCharges.Failed(DunningPolicy.MissingPaymentMethodCode, tenantId: _tenantId);
        var bus = new CapturingMessageBus();

        var result = await RetryAsync(payment, bus, "retry-1", withoutMethod: true);

        Assert.Equal("Payment.RetryRequiresNewPaymentMethod", result.Error.Code);
        Assert.Equal(PaymentStatus.Failed, payment.Status);
        Assert.Empty(bus.Published);
    }

    private Task<Result<SaaSPaymentAdminDetailResponse>> RetryAsync(
        SaaSPayment payment,
        CapturingMessageBus bus,
        string key,
        string reason = OperatorCharges.Reason,
        DateTime? defaultSinceUtc = null,
        bool withoutMethod = false
    ) =>
        RetrySaaSPaymentByOperatorHandler.Handle(
            new RetrySaaSPaymentByOperatorCommand(payment.Id, reason, null, key, Actor, OperatorStamps.Operator),
            new FakeSaaSPaymentRepository { ByIdAnyTenant = payment },
            new DefaultMethodCustomers(_tenantId, defaultSinceUtc, withoutMethod),
            new FakePaymentAdapterFactory(new FakePaymentProvider()),
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            new FakePaymentAppMetrics(),
            new FakeCorrelationContext(),
            bus,
            CancellationToken.None
        );

    private sealed class DefaultMethodCustomers(Guid tenantId, DateTime? attachedAtUtc = null, bool none = false)
        : ITenantProviderCustomerRepository
    {
        private readonly TenantProviderCustomer? _customer = none ? null : Customer(tenantId, attachedAtUtc);

        private static TenantProviderCustomer Customer(Guid tenantId, DateTime? attachedAtUtc)
        {
            var customer = TenantProviderCustomer
                .Register(
                    tenantId,
                    PaymentProviderCode.Stripe,
                    ProviderCustomerReference.Create(PaymentProviderCode.Stripe, "cus_default").Value,
                    "office@example.test",
                    DateTime.UtcNow
                )
                .Value;
            customer.AttachPaymentMethod(
                "pm_default",
                "visa",
                "4242",
                12,
                2030,
                true,
                attachedAtUtc ?? DateTime.UtcNow
            );
            return customer;
        }

        public Task<TenantProviderCustomer?> GetByTenantAndProviderAsync(
            Guid tenantId,
            PaymentProviderCode code,
            CancellationToken ct = default
        ) => Task.FromResult<TenantProviderCustomer?>(_customer);

        public Task<TenantProviderCustomer?> GetByIdAsync(
            Guid tenantProviderCustomerId,
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<TenantProviderCustomer?>(_customer);

        public Task<IReadOnlyList<TenantProviderCustomer>> GetWithMethodsExpiringBeforeAsync(
            DateTime cutoffUtc,
            int batchSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantProviderCustomer>>([]);

        public Task AddAsync(TenantProviderCustomer added, CancellationToken ct = default) => Task.CompletedTask;
    }
}
