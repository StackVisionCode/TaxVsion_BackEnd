using BuildingBlocks.Common;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Subscriptions.IntegrationEvents;
using TaxVision.Auth.Application.TenantDomains;
using TaxVision.Auth.Application.Users;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using Xunit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// Fase 3 del plan de Expiración/Dunning: Auth resuelve el admin/owner y republica el email-request para
/// que Notification lo envíe. Cubre qué estados notifican (Suspended/Expired y Active solo por
/// recuperación) y que el RenewUrl se arma con el subdominio del tenant.
/// </summary>
public sealed class TenantSubscriptionEmailConsumerTests
{
    // ---------- A6: el re-anuncio del job de anti-entropía NO avisa a nadie ----------

    [Theory]
    [InlineData("Expired")]
    [InlineData("Suspended")]
    [InlineData("Active")]
    public async Task A_reconciliation_never_sends_an_email(string status)
    {
        // `Expired` y `Suspended` notifican SIN mirar el motivo, así que el job de anti-entropía —que
        // re-anuncia el estado actual a diario para que Auth converja— le habría mandado al tenant el
        // correo de "tu suscripción venció" todos los días.
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, status, nameof(SubscriptionChangeReason.Reconciliation)),
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(bus.Published);
    }

    // El último cobro automático fallido ya mandó un correo que dice que se suspendió: no se repite.
    [Fact]
    public async Task A_suspension_already_explained_by_the_failed_charge_email_sends_nothing()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Suspended", nameof(SubscriptionChangeReason.RenewalPaymentFailed)) with
            {
                NotifiedByChargeFailedEmail = true,
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task A_real_expiration_still_sends_the_email()
    {
        // La otra mitad: silenciar el re-anuncio no puede silenciar la transición de verdad.
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Expired", nameof(SubscriptionChangeReason.SuspensionTimeout)),
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Single(bus.Published);
    }

    [Fact]
    public async Task Suspended_publishes_email_request_for_primary_admin_with_subdomain_url()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Suspended", nameof(SubscriptionChangeReason.RenewalPaymentFailed)),
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("owner@office.com", request.Email);
        Assert.Equal("Carlos", request.FirstName);
        Assert.Equal("Suspended", request.Status);
        Assert.Equal("https://coretaxpro.taxproffice.com", request.RenewUrl);
    }

    [Fact]
    public async Task Active_by_recovery_publishes_reactivated_email()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.PaymentRecovered)),
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("Active", request.Status);
    }

    // Cancelar al fin del período NO cambia el estado (sigue Active): el aviso se reconoce por el motivo, y
    // arrastra la fecha hasta la que llega el acceso ya pagado.
    [Fact]
    public async Task A_scheduled_cancellation_publishes_the_email_with_the_access_end_date()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var accessEndsAtUtc = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var evt = StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.CancellationScheduled)) with
        {
            AccessEndsAtUtc = accessEndsAtUtc,
        };

        await TenantSubscriptionEmailConsumer.Handle(
            evt,
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("Active", request.Status);
        Assert.Equal(nameof(SubscriptionChangeReason.CancellationScheduled), request.Reason);
        Assert.Equal(accessEndsAtUtc, request.AccessEndsAtUtc);
    }

    [Theory]
    [InlineData("Active", nameof(SubscriptionChangeReason.TrialConverted))] // alta normal, no recuperación
    [InlineData("PastDue", nameof(SubscriptionChangeReason.RenewalPaymentFailed))] // transitorio, aún no notifica
    [InlineData("Trialing", nameof(SubscriptionChangeReason.TrialConverted))]
    [InlineData("Cancelled", nameof(SubscriptionChangeReason.CancellationRequested))]
    public async Task Non_notifying_states_publish_nothing(string status, string reason)
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, status, reason),
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task No_primary_admin_publishes_nothing()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Suspended", nameof(SubscriptionChangeReason.SuspensionTimeout)),
            new FakeUserRepository(admin: null),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        Assert.Empty(bus.Published);
    }

    // D11 del plan único: el aviso de que cambian las condiciones del plan llega al admin con la fecha y el resumen.
    [Theory]
    [InlineData("Active")]
    [InlineData("Trialing")]
    [InlineData("PastDue")]
    public async Task A_scheduled_plan_terms_change_notifies_the_admin_with_its_date_and_summary(string status)
    {
        var tenantId = Guid.NewGuid();
        var migrationId = Guid.NewGuid();
        var effectiveAt = new DateTime(2026, 12, 15, 0, 0, 0, DateTimeKind.Utc);
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, status, nameof(SubscriptionChangeReason.VersionChangeScheduled)) with
            {
                VersionChangeEffectiveAtUtc = effectiveAt,
                VersionChangeSummary = "price $129.00 → $99.00 per month",
                MigrationId = migrationId,
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(nameof(SubscriptionChangeReason.VersionChangeScheduled), request.Reason);
        Assert.Equal(effectiveAt, request.VersionChangeEffectiveAtUtc);
        Assert.Equal("price $129.00 → $99.00 per month", request.VersionChangeSummary);
        Assert.Equal(migrationId, request.MigrationId);
    }

    // Cambio de ciclo: no es una transición, pero el admin recibe lo cobrado, el ciclo y las fechas.
    [Fact]
    public async Task A_billing_cycle_change_notifies_the_admin_with_amount_cadence_and_dates()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.BillingCycleChanged)) with
            {
                Amount = "1589.00",
                Cadence = "year",
                DateCharged = "November 12, 2026",
                NextChargeDate = "November 12, 2027",
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(nameof(SubscriptionChangeReason.BillingCycleChanged), request.Reason);
        Assert.Equal(("1589.00", "year"), (request.Amount, request.Cadence));
        Assert.Equal(("November 12, 2026", "November 12, 2027"), (request.DateCharged, request.NextChargeDate));
    }

    // V2-F6-L17: la extensión del período no es una transición, pero el admin recibe la nueva fecha de fin.
    [Fact]
    public async Task A_period_extension_notifies_the_admin_with_the_new_end_date()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var newEnd = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.PeriodExtended)) with
            {
                AccessEndsAtUtc = newEnd,
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(nameof(SubscriptionChangeReason.PeriodExtended), request.Reason);
        Assert.Equal(newEnd, request.AccessEndsAtUtc);
    }

    // PW-05: el cambio que propuso un operador llega al admin con el plan, el importe y la fecha límite.
    [Fact]
    public async Task An_operator_plan_change_proposal_notifies_the_admin()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();
        var approveBy = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.OperatorPlanChangeProposed)) with
            {
                AccessEndsAtUtc = approveBy,
                ItemDescription = "Pro",
                Amount = "69.00",
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(nameof(SubscriptionChangeReason.OperatorPlanChangeProposed), request.Reason);
        Assert.Equal(
            (approveBy, "Pro", "69.00"),
            (request.AccessEndsAtUtc!.Value, request.ItemDescription, request.Amount)
        );
    }

    // E4: el aviso de la renovación anual dice cuánto se cobrará (plan más extras) y cada cuánto.
    [Fact]
    public async Task The_yearly_renewal_reminder_carries_the_total_and_the_cadence()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await RenewalUpcomingEmailConsumer.Handle(
            new SubscriptionRenewalUpcomingIntegrationEvent
            {
                TenantId = tenantId,
                TenantSubscriptionId = Guid.NewGuid(),
                DueAtUtc = DateTime.UtcNow.AddDays(30),
                DaysUntilDue = 30,
                PlanCode = "enterprise",
                PlanName = "Enterprise",
                AmountCents = 158_900,
                Currency = "USD",
                BillingCycle = "Yearly",
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal(("1589.00", "year"), (request.Amount, request.Cadence));
        Assert.Equal(30, request.DaysUntilRenewal);
    }

    // Análisis 2026-11-11: el aviso de renovación mostraba el código del plan ("enterprise") como nombre.
    [Fact]
    public async Task The_renewal_reminder_names_the_plan_and_not_its_code()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await RenewalUpcomingEmailConsumer.Handle(
            new SubscriptionRenewalUpcomingIntegrationEvent
            {
                TenantId = tenantId,
                TenantSubscriptionId = Guid.NewGuid(),
                DueAtUtc = DateTime.UtcNow.AddDays(7),
                DaysUntilDue = 7,
                PlanCode = "enterprise",
                PlanName = "Enterprise",
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("Enterprise", request.PlanName);
    }

    // Cobro automático: el correo dice qué se cobró, el descuento si lo hubo y lleva al historial de recibos.
    [Fact]
    public async Task A_recurring_charge_forwards_what_was_charged_its_discount_and_the_receipts_link()
    {
        var tenantId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        await TenantSubscriptionEmailConsumer.Handle(
            StatusEvent(tenantId, "Active", nameof(SubscriptionChangeReason.RecurringChargeSucceeded)) with
            {
                Amount = "12.00",
                ItemDescription = "Subscription renewal",
                DiscountAmount = "3.00",
                DiscountLabel = "Promo code SPRI...0420 · 20% off",
            },
            AdminRepo(tenantId),
            TenantRegistry(tenantId, "coretaxpro"),
            bus,
            Domain("taxproffice.com"),
            new NoopCorrelationContext(),
            NullLogger<TenantSubscriptionEmailRequestedIntegrationEvent>.Instance,
            CancellationToken.None
        );

        var request = Assert.IsType<TenantSubscriptionEmailRequestedIntegrationEvent>(Assert.Single(bus.Published));
        Assert.Equal("Subscription renewal", request.ItemDescription);
        Assert.Equal(("3.00", "Promo code SPRI...0420 · 20% off"), (request.DiscountAmount, request.DiscountLabel));
        // El historial y el plan están en el Account, no en el CRM de la oficina.
        Assert.Equal("https://www.taxproffice.com/account/billing", request.ReceiptUrl);
        Assert.Equal("https://www.taxproffice.com/account/plan", request.ManageUrl);
    }

    private static TenantSubscriptionStatusChangedIntegrationEvent StatusEvent(
        Guid tenantId,
        string status,
        string reason
    ) =>
        new()
        {
            TenantId = tenantId,
            TenantSubscriptionId = Guid.NewGuid(),
            Status = status,
            PreviousStatus = "Active",
            Reason = reason,
        };

    private static FakeUserRepository AdminRepo(Guid tenantId) =>
        new(User.Register(tenantId, "Carlos", "Castillo", "owner@office.com", "hash", UserActorType.TenantAdmin).Value);

    private static FakeTenantRegistry TenantRegistry(Guid tenantId, string subDomain) =>
        new(Tenant.Register(tenantId, "Office", subDomain, TenantKind.Customer, "Etc/UTC").Value);

    private static FixedPlatformSettings Domain(string baseDomain) => FixedPlatformSettings.For(baseDomain);

    private sealed class FakeUserRepository(User? admin) : IUserRepository
    {
        public Task<IReadOnlyList<User>> GetActiveStaffForSlotGatingAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<IReadOnlyList<User>> GetActiveByRoleAsync(
            Guid tenantId,
            Guid roleId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<User>>([]);

        public Task<PagedResult<TenantOwnerReconciliationResponse>> ListTenantOwnersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<TenantOwnerReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<CustomerPortalAccountReconciliationResponse>> ListPortalAccountsForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<CustomerPortalAccountReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<StaffUserReconciliationResponse>> ListStaffUsersForReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<StaffUserReconciliationResponse>([], page, size, 0));

        public Task<PagedResult<UserDirectoryReconciliationResponse>> ListUsersForDirectoryReconciliationAsync(
            int page,
            int size,
            CancellationToken ct = default
        ) => Task.FromResult(new PagedResult<UserDirectoryReconciliationResponse>([], page, size, 0));

        public Task<int> CountActiveAdminsAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<User?> GetPrimaryAdminAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult(admin);

        public Task<User?> GetByIdAsync(Guid id, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<User?> GetByEmailAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<bool> EmailExistsAsync(
            Guid tenantId,
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetPortalUserByCustomerAsync(
            Guid tenantId,
            Guid customerId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task<User?> GetByOnboardingIdAsync(Guid onboardingId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<Guid>> GetActiveTenantIdsByEmailAsync(
            string email,
            UserAccountKind kind,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task AddAsync(User user, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<int> CountActiveAsync(Guid tenantId, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<(IReadOnlyList<User> Items, int TotalCount)> GetPagedAsync(
            Guid tenantId,
            int page,
            int size,
            string? search,
            bool? isActive,
            Guid? customerId = null,
            UserAccountKind? accountKind = null,
            CancellationToken ct = default
        ) => throw new NotSupportedException();
    }

    private sealed class FakeTenantRegistry(Tenant tenant) : ITenantRegistry
    {
        public Task<Tenant?> GetByIdAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<Tenant?>(tenant);

        public Task SetBillingBlockedAsync(
            Guid tenantId,
            bool blocked,
            string? reason,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task UpsertCreatedAsync(
            Guid tenantId,
            string name,
            string subDomain,
            TenantKind kind,
            string defaultTimeZoneId,
            CancellationToken ct = default
        ) => throw new NotSupportedException();

        public Task SetActiveAsync(Guid tenantId, bool isActive, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    private sealed class NoopCorrelationContext : ICorrelationContext
    {
        public string CorrelationId => "test-correlation-id";

        public void Set(string correlationId) { }

        public IDisposable Push(string correlationId) => NullDisposable.Instance;

        private sealed class NullDisposable : IDisposable
        {
            public static readonly NullDisposable Instance = new();

            public void Dispose() { }
        }
    }
}
