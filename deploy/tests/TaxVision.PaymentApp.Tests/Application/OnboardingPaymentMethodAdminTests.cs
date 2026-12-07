using BuildingBlocks.Common;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Options;
using TaxVision.PaymentApp.Application.Abstractions;
using TaxVision.PaymentApp.Application.Abstractions.Payments;
using TaxVision.PaymentApp.Application.Admin.Commands;
using TaxVision.PaymentApp.Application.Admin.Queries;
using TaxVision.PaymentApp.Application.Platform;
using TaxVision.PaymentApp.Domain.Audit;
using TaxVision.PaymentApp.Domain.PaymentMethods;
using TaxVision.PaymentApp.Domain.ValueObjects;
using TaxVision.PaymentApp.Infrastructure.Providers.Catalog;
using TaxVision.PaymentApp.Infrastructure.Providers.PayPal;
using TaxVision.PaymentApp.Infrastructure.Providers.Stripe;
using TaxVision.PaymentApp.Tests.TestDoubles;

namespace TaxVision.PaymentApp.Tests.Application;

public sealed class OnboardingPaymentMethodAdminTests
{
    [Fact]
    public async Task Set_availability_disables_method_and_audits_change()
    {
        var overrides = new InMemoryOnboardingPaymentMethodOverrideRepository();
        var catalog = CreateCatalog(overrides);
        var audit = new FakePaymentAuditLogWriter();
        var unitOfWork = new FakeUnitOfWork();
        var actorUserId = Guid.NewGuid();

        var result = await SetOnboardingPaymentMethodAvailabilityHandler.Handle(
            new SetOnboardingPaymentMethodAvailabilityCommand(
                PaymentProviderCode.Stripe,
                PaymentMethodKind.Card,
                Enabled: false,
                DisabledReason: "Maintenance",
                actorUserId
            ),
            catalog,
            overrides,
            audit,
            unitOfWork,
            new CapturingMessageBus(),
            new FakeCorrelationContext(),
            new FixedTimeProvider(DateTimeOffset.Parse("2026-09-04T12:00:00Z")),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.Enabled);
        Assert.Equal("Maintenance", result.Value.DisabledReason);
        Assert.True(result.Value.HasOverride);
        Assert.Equal(1, unitOfWork.Saves);
        var entry = Assert.Single(audit.Entries);
        Assert.Equal(PaymentAuditAction.OnboardingPaymentMethodAvailabilityChanged, entry.Action);
        Assert.Equal("test-correlation", entry.CorrelationId);

        var checkoutGate = await catalog.EnsureEnabledAsync(
            PaymentProviderCode.Stripe,
            PaymentMethodKind.Card,
            Guid.NewGuid(),
            "Monthly",
            "USD"
        );
        Assert.True(checkoutGate.IsFailure);
        Assert.Equal("PaymentMethod.Disabled", checkoutGate.Error.Code);
    }

    [Fact]
    public async Task Set_availability_by_operator_records_platform_audit()
    {
        var overrides = new InMemoryOnboardingPaymentMethodOverrideRepository();
        var bus = new CapturingMessageBus();

        var result = await SetOnboardingPaymentMethodAvailabilityHandler.Handle(
            new SetOnboardingPaymentMethodAvailabilityCommand(
                PaymentProviderCode.Stripe,
                PaymentMethodKind.Card,
                Enabled: false,
                DisabledReason: "Provider maintenance window",
                OperatorStamps.OperatorId,
                OperatorStamps.Operator
            ),
            CreateCatalog(overrides),
            overrides,
            new FakePaymentAuditLogWriter(),
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelationContext(),
            new FixedTimeProvider(DateTimeOffset.Parse("2026-09-04T12:00:00Z")),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var audit = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(PaymentAppOperatorAudit.PaymentMethodAvailabilityChanged, audit.Action);
        Assert.Equal("Stripe:Card", audit.ResourceId);
        Assert.Equal("Provider maintenance window", audit.Reason);
        Assert.Contains("\"enabled\":false", audit.AfterJson);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Operator_reason_goes_to_the_audits_and_never_to_the_public_text(bool enabled)
    {
        var overrides = new InMemoryOnboardingPaymentMethodOverrideRepository();
        var writer = new FakePaymentAuditLogWriter();
        var bus = new CapturingMessageBus();

        var result = await SetAvailabilityAsync(
            enabled,
            "Chargeback investigation in progress",
            overrides,
            writer,
            new FakeUnitOfWork(),
            bus
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(enabled ? null : "DisabledByPlatform", result.Value.DisabledReason);
        Assert.Equal("Chargeback investigation in progress", Assert.Single(writer.Entries).Reason);
        Assert.Equal("Chargeback investigation in progress", OperatorStamps.SingleAudit(bus.Published).Reason);
    }

    [Fact]
    public async Task A_short_operator_reason_changes_nothing()
    {
        var overrides = new InMemoryOnboardingPaymentMethodOverrideRepository();
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetAvailabilityAsync(
            enabled: false,
            "short",
            overrides,
            new FakePaymentAuditLogWriter(),
            unitOfWork,
            new CapturingMessageBus()
        );

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(await overrides.ListAsync());
    }

    private static Task<Result<OnboardingPaymentMethodAdminResponse>> SetAvailabilityAsync(
        bool enabled,
        string reason,
        IOnboardingPaymentMethodOverrideRepository overrides,
        IPaymentAuditLogWriter writer,
        IUnitOfWork unitOfWork,
        CapturingMessageBus bus
    ) =>
        SetOnboardingPaymentMethodAvailabilityHandler.Handle(
            new SetOnboardingPaymentMethodAvailabilityCommand(
                PaymentProviderCode.Stripe,
                PaymentMethodKind.Card,
                enabled,
                DisabledReason: null,
                OperatorStamps.OperatorId,
                OperatorStamps.Operator,
                reason
            ),
            CreateCatalog(overrides),
            overrides,
            writer,
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            new FixedTimeProvider(DateTimeOffset.Parse("2026-09-04T12:00:00Z")),
            CancellationToken.None
        );

    private static ConfiguredOnboardingPaymentMethodCatalog CreateCatalog(
        IOnboardingPaymentMethodOverrideRepository overrides
    ) =>
        new(
            Options.Create(new PaymentMethodCatalogOptions()),
            Options.Create(new StripeOptions { SecretKey = "sk_test_123", WebhookSecret = "whsec_123" }),
            Options.Create(
                new PayPalOptions
                {
                    ClientId = "paypal-client-id",
                    ClientSecret = "paypal-client-secret",
                    WebhookId = "paypal-webhook-id",
                }
            ),
            overrides
        );

    private sealed class InMemoryOnboardingPaymentMethodOverrideRepository : IOnboardingPaymentMethodOverrideRepository
    {
        private readonly List<OnboardingPaymentMethodOverride> _overrides = [];

        public Task<IReadOnlyList<OnboardingPaymentMethodOverride>> ListAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<OnboardingPaymentMethodOverride>>(_overrides);

        public Task<OnboardingPaymentMethodOverride?> GetAsync(
            PaymentProviderCode providerCode,
            string method,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                _overrides.FirstOrDefault(x =>
                    x.ProviderCode == providerCode
                    && string.Equals(x.Method, method, StringComparison.OrdinalIgnoreCase)
                )
            );

        public Task AddAsync(OnboardingPaymentMethodOverride paymentMethodOverride, CancellationToken ct = default)
        {
            _overrides.Add(paymentMethodOverride);
            return Task.CompletedTask;
        }
    }

    private sealed class FakePaymentAuditLogWriter : IPaymentAuditLogWriter
    {
        public List<PaymentAuditEntry> Entries { get; } = [];

        public Task AppendAsync(PaymentAuditEntry entry, CancellationToken ct = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int Saves { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            Saves++;
            return Task.FromResult(1);
        }
    }

    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId { get; private set; } = "test-correlation";

        public void Set(string correlationId) => CorrelationId = correlationId;

        public IDisposable Push(string correlationId)
        {
            var previous = CorrelationId;
            CorrelationId = correlationId;
            return new Restore(() => CorrelationId = previous);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }
}
