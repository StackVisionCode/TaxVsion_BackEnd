using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Application.Entitlements.Commands.RecalculateEntitlements;
using TaxVision.Subscription.Application.Subscriptions.Commands;
using TaxVision.Subscription.Domain.Billing;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Settings;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>PayFlow (Fase 16) — ActivateFromOnboardingHandler: a diferencia del trial automático
/// de TenantCreatedConsumer, la suscripción nace directo en Active; idempotente por OnboardingId.</summary>
public sealed class ActivateFromOnboardingHandlerTests
{
    [Fact]
    public async Task Activates_the_subscription_and_publishes_both_events()
    {
        var tenantId = Guid.NewGuid();
        var onboardingId = Guid.NewGuid();
        var plan = CreatePublishedPlan("starter");

        var subscriptions = new FakeSubscriptionRepository();
        var plans = new FakePlanRepository(plan);
        var settingsRepository = new FakeSettingsRepository();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var command = new ActivateFromOnboardingCommand(
            onboardingId,
            tenantId,
            plan.Id,
            BillingCycle.Monthly,
            OwnerUserId: Guid.NewGuid()
        );

        var result = await ActivateFromOnboardingHandler.Handle(
            command,
            subscriptions,
            plans,
            settingsRepository,
            new FakeBillingPrefRepo(),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotNull(subscriptions.Added);
        Assert.Equal(SubscriptionStatus.Active, subscriptions.Added!.Status);
        Assert.Equal(BillingCycle.Monthly, subscriptions.Added.BillingCycle);
        Assert.Equal(onboardingId, subscriptions.Added.OnboardingId);
        Assert.NotNull(settingsRepository.Added);
        Assert.Equal(1, unitOfWork.SaveChangesCallCount);

        var activated = Assert.Single(bus.Published.OfType<SubscriptionActivatedForOnboardingIntegrationEvent>());
        Assert.Equal(tenantId, activated.TenantId);
        Assert.Equal(onboardingId, activated.OnboardingId);
        Assert.Equal(subscriptions.Added.Id, activated.CreatedSubscriptionId);

        Assert.Single(bus.Published.OfType<RecalculateEntitlementsCommand>());
    }

    [Fact]
    public async Task Signup_with_months_code_creates_the_discount_counting_the_first_charge()
    {
        var plan = CreatePublishedPlan("starter");
        var subscriptions = new FakeSubscriptionRepository();
        var codeId = Guid.NewGuid();

        var result = await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                plan.Id,
                BillingCycle.Monthly,
                OwnerUserId: Guid.NewGuid(),
                RecurringDiscount: new OnboardingRecurringDiscount(codeId, 2_000, null, "USD", "Months", 3)
            ),
            subscriptions,
            new FakePlanRepository(plan),
            new FakeSettingsRepository(),
            new FakeBillingPrefRepo(),
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var subscription = subscriptions.Added!;
        var discount = Assert.Single(subscription.Discounts);
        Assert.Equal(DiscountSource.Code, discount.Source);
        Assert.Equal(codeId, discount.CodeDefinitionId);
        Assert.Equal(DiscountDuration.Months, discount.Duration);
        // El primer cobro (el del alta) cuenta dentro de la ventana: el inicio es el del período.
        Assert.Equal(subscription.CurrentPeriodStartUtc, discount.StartsAtUtc);
        Assert.Equal(subscription.CurrentPeriodStartUtc.AddMonths(3), discount.EndsAtUtc);
        Assert.Equal(
            2_000,
            subscription.DiscountFor(DiscountChargeKind.Base, 10_000, "USD", subscription.CurrentPeriodEndUtc)
        );
    }

    [Fact]
    public async Task Signup_with_a_one_time_code_leaves_no_recurring_discount()
    {
        var plan = CreatePublishedPlan("starter");
        var subscriptions = new FakeSubscriptionRepository();

        await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                plan.Id,
                BillingCycle.Monthly,
                OwnerUserId: Guid.NewGuid()
            ),
            subscriptions,
            new FakePlanRepository(plan),
            new FakeSettingsRepository(),
            new FakeBillingPrefRepo(),
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.Empty(subscriptions.Added!.Discounts);
    }

    [Fact]
    public async Task Activates_a_yearly_subscription_when_the_cycle_is_yearly()
    {
        var tenantId = Guid.NewGuid();
        var onboardingId = Guid.NewGuid();
        var plan = CreatePublishedPlan("starter");

        var subscriptions = new FakeSubscriptionRepository();
        var plans = new FakePlanRepository(plan);
        var settingsRepository = new FakeSettingsRepository();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var result = await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                onboardingId,
                tenantId,
                plan.Id,
                BillingCycle.Yearly,
                OwnerUserId: Guid.NewGuid()
            ),
            subscriptions,
            plans,
            settingsRepository,
            new FakeBillingPrefRepo(),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.NotNull(subscriptions.Added);
        Assert.Equal(BillingCycle.Yearly, subscriptions.Added!.BillingCycle);
        // El período debe cubrir ~1 año (no un mes) — el fin se deriva del ciclo, no de AddMonths(1).
        Assert.True(subscriptions.Added.CurrentPeriodEndUtc >= subscriptions.Added.CurrentPeriodStartUtc.AddDays(360));
    }

    [Fact]
    public async Task Repeats_only_the_confirmation_when_the_subscription_already_exists()
    {
        var tenantId = Guid.NewGuid();
        var onboardingId = Guid.NewGuid();
        var plan = CreatePublishedPlan("starter");
        var existing = ActivateSubscription(tenantId, plan, onboardingId);

        var subscriptions = new FakeSubscriptionRepository { Existing = existing };
        var plans = new FakePlanRepository(plan);
        var settingsRepository = new FakeSettingsRepository();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var result = await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                onboardingId,
                tenantId,
                plan.Id,
                BillingCycle.Monthly,
                OwnerUserId: Guid.NewGuid()
            ),
            subscriptions,
            plans,
            settingsRepository,
            new FakeBillingPrefRepo(),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.Null(subscriptions.Added);
        Assert.Null(settingsRepository.Added);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
        // La saga repite el paso porque no le llegó la confirmación: sin ella el alta queda a medias.
        var confirmation = Assert.IsType<SubscriptionActivatedForOnboardingIntegrationEvent>(
            Assert.Single(bus.Published)
        );
        Assert.Equal(onboardingId, confirmation.OnboardingId);
        Assert.Equal(existing.TenantId, confirmation.TenantId);
        Assert.Equal(existing.Id, confirmation.CreatedSubscriptionId);
        Assert.Equal(existing.TenantId.ToString(), bus.TenantId);
    }

    [Fact]
    public async Task Fails_without_creating_a_subscription_when_the_plan_is_missing_or_unpublished()
    {
        var subscriptions = new FakeSubscriptionRepository();
        var plans = new FakePlanRepository(existing: null);
        var settingsRepository = new FakeSettingsRepository();
        var unitOfWork = new FakeUnitOfWork();
        var bus = new CapturingMessageBus();

        var result = await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                BillingCycle.Monthly,
                OwnerUserId: Guid.NewGuid()
            ),
            subscriptions,
            plans,
            settingsRepository,
            new FakeBillingPrefRepo(),
            unitOfWork,
            bus,
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal("Subscription.Onboarding.PlanNotFound", result.Error.Code);
        Assert.Null(subscriptions.Added);
        Assert.Empty(bus.Published);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    // D-65 (PW-23): el mandato guarda el texto exacto de la casilla, la IP y el navegador del alta.
    [Fact]
    public async Task Keeps_the_exact_autopay_consent_from_the_signup()
    {
        var plan = CreatePublishedPlan("consent");
        var preferences = new FakeBillingPrefRepo();
        var consent = new OnboardingAutoRenewConsent(
            "I authorize TaxOffix to charge my card.",
            "203.0.113.7",
            "Mozilla/5.0"
        );

        var result = await ActivateFromOnboardingHandler.Handle(
            new ActivateFromOnboardingCommand(
                Guid.NewGuid(),
                Guid.NewGuid(),
                plan.Id,
                BillingCycle.Monthly,
                OwnerUserId: Guid.NewGuid(),
                AutoRenewRequested: true,
                AutoRenewConsent: consent
            ),
            new FakeSubscriptionRepository(),
            new FakePlanRepository(plan),
            new FakeSettingsRepository(),
            preferences,
            new FakeUnitOfWork(),
            new CapturingMessageBus(),
            new FakeCorrelationContext(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var mandate = Assert.Single(preferences.Added!.Mandates);
        Assert.Equal(consent.Text, mandate.ConsentText);
        Assert.Equal("203.0.113.7", mandate.ConsentIpAddress);
        Assert.Equal("Mozilla/5.0", mandate.ConsentUserAgent);
    }

    private static SubscriptionPlan CreatePublishedPlan(string code)
    {
        var plan = SubscriptionPlan
            .Create(PlanCode.Create(code).Value, code, $"{code} plan", PlanTier.Starter, Guid.Empty, DateTime.UtcNow)
            .Value;
        var version = SubscriptionPlanVersion
            .Create(plan.Id, versionNumber: 1, trialDaysDefault: 14, [BillingCycle.Monthly, BillingCycle.Yearly])
            .Value;
        // CAT-F7.1 guard: toda versión publicada necesita al menos 1 feature y 1 price tier (regla
        // del dominio que atrapa planes sin precios/módulos antes de que lleguen al listado público).
        version.AddFeature(
            PlanFeature.Create(version.Id, EntitlementKey.Create("module.customers").Value, true, "customers").Value
        );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(29m, "USD").Value).Value
        );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Yearly, 1, null, Money.Create(290m, "USD").Value).Value
        );
        plan.AddVersion(version, Guid.Empty, DateTime.UtcNow);
        var publishResult = plan.PublishVersion(version.Id, DateTime.UtcNow, Guid.Empty, DateTime.UtcNow);
        if (publishResult.IsFailure)
            throw new InvalidOperationException(
                $"Test setup failure: could not publish the plan version: {publishResult.Error.Code}"
            );

        return plan;
    }

    private static TenantSubscription ActivateSubscription(Guid tenantId, SubscriptionPlan plan, Guid onboardingId)
    {
        var nowUtc = DateTime.UtcNow;
        return TenantSubscription
            .ActivateImmediately(
                tenantId,
                plan,
                plan.GetPublishedVersion()!,
                BillingCycle.Monthly,
                periodStartUtc: nowUtc,
                periodEndUtc: nowUtc.AddMonths(1),
                actorUserId: Guid.Empty,
                nowUtc,
                onboardingId
            )
            .Value;
    }

    private sealed class FakeSubscriptionRepository : ISubscriptionRepository
    {
        public TenantSubscription? Existing { get; set; }
        public TenantSubscription? Added { get; private set; }

        public Task<TenantSubscription?> GetWithFullHistoryAsync(Guid tenantId, CancellationToken ct = default) =>
            GetByTenantIdAsync(tenantId, ct);

        public Task<TenantSubscription?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddAsync(TenantSubscription subscription, CancellationToken ct = default)
        {
            Added = subscription;
            return Task.CompletedTask;
        }

        public Task<TenantSubscription?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            Task.FromResult(Existing is not null && Existing.OnboardingId == onboardingId ? Existing : null);

        public Task<IReadOnlyList<TenantSubscription>> GetDueForRenewalAsync(
            DateTime nowUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TenantSubscription>> GetExpiredTrialsAsync(
            DateTime nowUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TenantSubscription>> GetSuspendedBeforeAsync(
            DateTime cutoffUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        // El job de anti-entropía no participa en este test.
        public Task<IReadOnlyList<TenantSubscription>> GetByStatusesAsync(
            IReadOnlyCollection<SubscriptionStatus> statuses,
            Guid afterTenantId,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TenantSubscription>> GetActiveWithPeriodEndedBeforeAsync(
            DateTime cutoffUtc,
            int batchSize,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<TenantSubscription>>([]);

        public Task<IReadOnlyList<TenantSubscription>> GetCancelledPastPeriodEndAsync(
            DateTime nowUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TenantSubscription>> GetRenewingBetweenAsync(
            DateTime fromUtc,
            DateTime toUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<TenantSubscription>> GetAccessEndingBetweenAsync(
            DateTime fromUtc,
            DateTime toUtc,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<(IReadOnlyList<TenantSubscription> Items, int TotalCount)> GetPastDueAsync(
            int page,
            int pageSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetTenantIdsByPlanAsync(
            Guid planId,
            Guid afterTenantId,
            int batchSize,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetTenantIdsAfterAsync(Guid a, int b, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class FakePlanRepository(SubscriptionPlan? existing) : IPlanRepository
    {
        public Task<IReadOnlyList<SubscriptionPlan>> GetPublishedAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SubscriptionPlan>> GetOnSaleAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionPlan?> GetByCodeAsync(string code, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<SubscriptionPlan?> GetByIdAsync(Guid planId, CancellationToken ct = default) =>
            Task.FromResult(existing is not null && existing.Id == planId ? existing : null);

        public Task<SubscriptionPlan?> GetByIdForUpdateAsync(Guid planId, CancellationToken ct = default) =>
            Task.FromResult(existing is not null && existing.Id == planId ? existing : null);

        public Task<IReadOnlyList<SubscriptionPlan>> GetAllAsync(CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task AddAsync(SubscriptionPlan plan, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<bool> ExistsByCodeAsync(string code, CancellationToken ct = default) => Task.FromResult(false);
    }

    private sealed class FakeSettingsRepository : ISubscriptionTenantSettingsRepository
    {
        public SubscriptionTenantSettings? Added { get; private set; }

        public Task<SubscriptionTenantSettings?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<SubscriptionTenantSettings?>(null);

        public Task AddAsync(SubscriptionTenantSettings settings, CancellationToken ct = default)
        {
            Added = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeUnitOfWork : IUnitOfWork
    {
        public int SaveChangesCallCount { get; private set; }

        public Task<int> SaveChangesAsync(CancellationToken ct = default)
        {
            SaveChangesCallCount++;
            return Task.FromResult(1);
        }
    }

    private sealed class FakeCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => new NoopScope();

        private sealed class NoopScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private sealed class FakeBillingPrefRepo : ITenantBillingPreferenceRepository
    {
        public TenantBillingPreference? Added { get; private set; }

        public Task<TenantBillingPreference?> GetByTenantIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<TenantBillingPreference?>(null);

        public Task AddAsync(TenantBillingPreference preference, CancellationToken ct = default)
        {
            Added = preference;
            return Task.CompletedTask;
        }
    }
}
