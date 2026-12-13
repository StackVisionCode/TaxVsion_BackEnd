using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Seats;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Enforcement status-aware: los módulos del plan y de los add-ons se apagan cuando la base
/// no da acceso (Suspended/Cancelled/Expired/Draft) y se mantienen durante la morosidad (PastDue).</summary>
public sealed class EntitlementSnapshotBuilderTests
{
    [Fact]
    public async Task Active_subscription_keeps_plan_modules_on_and_merges_active_addons()
    {
        var snapshot = await BuildAsync(SubscriptionStatus.Active, withActiveAddOn: true);

        Assert.Equal("True", ModuleValue(snapshot, "module.documents"));
        Assert.Equal("true", ModuleValue(snapshot, "module.email")); // add-on fusionado
    }

    [Fact]
    public async Task Cancelled_add_on_keeps_its_module_until_the_paid_period_ends_and_does_not_renew()
    {
        // D-89 (PW-25): cancelar no corta al momento; sirve hasta el fin del período pagado y no se renueva.
        var snapshot = await BuildAsync(SubscriptionStatus.Active, withActiveAddOn: true, cancelAddOn: true);

        Assert.Equal("true", ModuleValue(snapshot, "module.email"));
    }

    [Fact]
    public void Cancelled_add_on_stops_renewing()
    {
        var (_, addOn) = BuildActiveModuleAddOn(Guid.NewGuid());

        Assert.True(addOn.CancelActive("no longer needed", Guid.Empty, DateTime.UtcNow).IsSuccess);

        Assert.False(addOn.AutoRenew);
        Assert.Null(addOn.NextRenewalAtUtc);
    }

    [Theory]
    [InlineData(SubscriptionStatus.PastDue)]
    public async Task Dunning_window_keeps_modules_on(SubscriptionStatus status)
    {
        var snapshot = await BuildAsync(status, withActiveAddOn: true);

        Assert.Equal("True", ModuleValue(snapshot, "module.documents"));
        Assert.Equal("true", ModuleValue(snapshot, "module.email"));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Cancelled)]
    [InlineData(SubscriptionStatus.Expired)]
    public async Task No_access_status_turns_plan_modules_off_and_drops_addon_modules(SubscriptionStatus status)
    {
        var snapshot = await BuildAsync(status, withActiveAddOn: true);

        Assert.Equal("False", ModuleValue(snapshot, "module.documents")); // módulo del plan apagado
        Assert.Null(ModuleValue(snapshot, "module.email")); // add-on no fusionado (dependiente)
        // El límite del plan se conserva (el gate es por módulo, no por cuota).
        Assert.Equal("3", ModuleValue(snapshot, "seats.max"));
    }

    /// <summary>Cupo: Active y PastDue cuentan (PastDue es la ventana de reintentos, grace natural);
    /// Suspended, Cancelled y Expired no cuentan — Suspended significa reintentos agotados. Si contara,
    /// el tenant podría seguir invitando empleados a seats que ya nadie está pagando.</summary>
    [Fact]
    public async Task Seat_count_excludes_suspended_cancelled_expired_but_keeps_pastdue()
    {
        var tenantId = Guid.NewGuid();
        var seats = new[]
        {
            BuildSeat(tenantId, SeatStatus.Active),
            BuildSeat(tenantId, SeatStatus.PastDue),
            BuildSeat(tenantId, SeatStatus.Suspended),
            BuildSeat(tenantId, SeatStatus.Cancelled),
            BuildSeat(tenantId, SeatStatus.Expired),
            BuildSeat(tenantId, SeatStatus.Available),
        };
        var plan = BuildPublishedPlan();
        var snapshot = await EntitlementSnapshotBuilder.BuildAsync(
            tenantId,
            new FakeSubscriptionRepo(BuildSubscription(tenantId, plan, SubscriptionStatus.Active)),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            new FakeSeatRepo(seats),
            new FakeTenantAddOnRepo([]),
            new FakeAddOnDefinitionRepository(),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            CancellationToken.None
        );

        Assert.True(snapshot.IsSuccess, snapshot.IsFailure ? snapshot.Error.Message : null);
        // Available + Active + PastDue = 3.
        Assert.Equal(3, snapshot.Value.SeatCount);
        Assert.Equal(1, snapshot.Value.AvailableSeatCount);
    }

    // D4: publicar una edición con menos asientos no le cambia la foto a quien firmó la anterior.
    [Fact]
    public async Task Publishing_an_edition_with_fewer_seats_does_not_change_a_contracted_customer()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var contracted = plan.GetPublishedVersion()!;
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);
        PlanTestData.PublishNewEdition(plan, monthlyUsd: 99m, seatsMax: 1);

        var snapshot = await EntitlementSnapshotBuilder.BuildAsync(
            tenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo([]),
            new FakeAddOnDefinitionRepository(),
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            CancellationToken.None
        );

        Assert.True(snapshot.IsSuccess, snapshot.IsFailure ? snapshot.Error.Message : null);
        Assert.Equal(contracted.Id, snapshot.Value.PlanVersionId);
        Assert.Equal("3", ModuleValue(snapshot.Value, "seats.max"));
        // Módulo base que la edición no lista: igual se enciende.
        Assert.Equal("True", ModuleValue(snapshot.Value, "module.customers"));
    }

    private static readonly Module[] ModuleCatalog =
    [
        Module.Create("customers", "Customers", "Customers").Value,
        Module.Create("documents", "Documents", "Documents").Value,
        Commercial("email"),
    ];

    private static Module Commercial(string code)
    {
        var module = Module.Create(code, code, code).Value;
        module.MarkAsCommercial();
        return module;
    }

    private static SubscriptionSeat BuildSeat(Guid tenantId, SeatStatus targetStatus)
    {
        var now = DateTime.UtcNow;
        var seat = SubscriptionSeat
            .Purchase(
                tenantId,
                SeatType.Standard,
                SeatSourceType.AddOn,
                sourceReferenceId: null,
                Money.Create(10m, "USD").Value,
                BillingCycle.Monthly,
                autoRenew: true,
                Guid.Empty,
                now
            )
            .Value;

        switch (targetStatus)
        {
            case SeatStatus.Available:
                return seat;
            case SeatStatus.Active:
                seat.Activate(now.AddDays(-5), now.AddDays(25), Guid.Empty, now);
                return seat;
            case SeatStatus.PastDue:
                seat.Activate(now.AddDays(-5), now.AddDays(25), Guid.Empty, now);
                seat.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, now);
                return seat;
            case SeatStatus.Suspended:
                seat.Activate(now.AddDays(-5), now.AddDays(25), Guid.Empty, now);
                seat.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, now);
                seat.SuspendAfterRetriesExhausted(Guid.Empty, now);
                return seat;
            case SeatStatus.Cancelled:
                seat.CancelBeforeActivation("test", Guid.Empty, now);
                return seat;
            case SeatStatus.Expired:
                seat.CancelBeforeActivation("test", Guid.Empty, now);
                seat.ExpireAfterCancellationPeriodEnded(Guid.Empty, now);
                return seat;
            default:
                throw new ArgumentOutOfRangeException(nameof(targetStatus));
        }
    }

    private static string? ModuleValue(TenantEntitlementSnapshot snapshot, string key)
    {
        foreach (var entry in snapshot.Entries)
            if (entry.Key.Value == key)
                return entry.Value;
        return null;
    }

    [Fact]
    public async Task An_office_with_billing_held_by_the_platform_has_its_modules_off()
    {
        // Suspendida o cerrada por la plataforma: sin módulos, sus procesos automáticos se detienen.
        var snapshot = await BuildAsync(SubscriptionStatus.Active, withActiveAddOn: true, billingHeld: true);

        Assert.Equal("False", ModuleValue(snapshot, "module.documents"));
        Assert.Null(ModuleValue(snapshot, "module.email"));
        Assert.Equal("3", ModuleValue(snapshot, "seats.max"));
    }

    private static async Task<TenantEntitlementSnapshot> BuildAsync(
        SubscriptionStatus status,
        bool withActiveAddOn,
        bool billingHeld = false,
        bool cancelAddOn = false
    )
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, status);
        if (billingHeld)
            subscription.ApplyTenantStatus(tenantIsActive: false, tenantVersion: 1, DateTime.UtcNow);

        var addOnDefs = new FakeAddOnDefinitionRepository();
        var addOns = new List<TenantAddOn>();
        if (withActiveAddOn)
        {
            var (def, addOn) = BuildActiveModuleAddOn(tenantId);
            addOnDefs = new FakeAddOnDefinitionRepository(def);
            if (cancelAddOn)
                Assert.True(addOn.CancelActive("no longer needed", Guid.Empty, DateTime.UtcNow).IsSuccess);
            addOns.Add(addOn);
        }

        var result = await EntitlementSnapshotBuilder.BuildAsync(
            tenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo(addOns),
            addOnDefs,
            new FakeEntitlementOverrideRepo(),
            new FakeSnapshotRepo(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static SubscriptionPlan BuildPublishedPlan()
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("starter").Value, "Starter", "Starter plan", PlanTier.Starter, Guid.Empty, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        version.AddEntitlementDefinition(
            PlanEntitlementDefinition
                .Create(
                    version.Id,
                    EntitlementKey.Create("seats.max").Value,
                    EntitlementValueType.Int,
                    "3",
                    "seats.max"
                )
                .Value
        );
        version.AddFeature(
            PlanFeature
                .Create(version.Id, EntitlementKey.Create("module.documents").Value, true, "module.documents")
                .Value
        );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(49m, "USD").Value).Value
        );
        plan.AddVersion(version, Guid.Empty, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Guid.Empty, nowUtc);
        return plan;
    }

    private static TenantSubscription BuildSubscription(Guid tenantId, SubscriptionPlan plan, SubscriptionStatus status)
    {
        var nowUtc = DateTime.UtcNow;
        var subscription = TenantSubscription
            .ActivateImmediately(
                tenantId,
                plan,
                plan.GetPublishedVersion()!,
                BillingCycle.Monthly,
                nowUtc.AddDays(-10),
                nowUtc.AddDays(20),
                Guid.Empty,
                nowUtc
            )
            .Value;

        switch (status)
        {
            case SubscriptionStatus.Active:
                break;
            case SubscriptionStatus.PastDue:
                subscription.MarkPastDueBecauseRenewalFailed("card_declined", Guid.Empty, nowUtc);
                break;
            case SubscriptionStatus.Suspended:
                subscription.SuspendForPolicyViolation("test", Guid.Empty, nowUtc);
                break;
            case SubscriptionStatus.Cancelled:
                subscription.CancelImmediately("test", Guid.Empty, nowUtc);
                break;
            case SubscriptionStatus.Expired:
                subscription.CancelImmediately("test", Guid.Empty, nowUtc);
                subscription.ExpireAfterCancellationPeriodEnded(Guid.Empty, nowUtc);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(status), status, "unsupported in test");
        }

        Assert.Equal(status, subscription.Status);
        return subscription;
    }

    private static (AddOnDefinition Definition, TenantAddOn AddOn) BuildActiveModuleAddOn(Guid tenantId)
    {
        var nowUtc = DateTime.UtcNow;
        var def = AddOnDefinition
            .Create(
                AddOnCode.Create("email.addon").Value,
                "Email",
                "Email",
                "module",
                false,
                [BillingCycle.Monthly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        def.AddFeature(AddOnFeature.Create(def.Id, EntitlementKey.Create("module.email").Value, true).Value);
        def.Publish(Guid.Empty, nowUtc);

        var addOn = TenantAddOn
            .Purchase(tenantId, def, 1, Money.Zero("USD"), BillingCycle.Monthly, true, Guid.Empty, nowUtc)
            .Value;
        return (def, addOn);
    }

    // Plan a la medida: sin notas, la foto sale exactamente igual que antes de existir esta función.
    [Fact]
    public async Task Office_without_overrides_gets_exactly_the_same_snapshot()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);
        var otherOffice = Override(Guid.NewGuid(), "seats.max", EntitlementValueType.Int, "99");

        var without = await BuildWithAsync(tenantId, plan, subscription, new FakeEntitlementOverrideRepo());
        var withOtherOfficeNote = await BuildWithAsync(
            tenantId,
            plan,
            subscription,
            new FakeEntitlementOverrideRepo(otherOffice)
        );

        Assert.Equal(Lines(without), Lines(withOtherOfficeNote));
        Assert.DoesNotContain(without.Entries, e => e.Source == EntitlementSource.Override);
    }

    // El registro tipado de claves no cambia ninguna foto vigente: cada valor cabe en su rango y los de plataforma
    // siguen siendo los mismos.
    [Fact]
    public async Task Current_snapshot_keeps_its_values_and_every_value_fits_the_key_registry()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);

        var snapshot = await BuildWithAsync(tenantId, plan, subscription, new FakeEntitlementOverrideRepo());

        foreach (var seed in EntitlementKeyCatalog.PlatformDefaults)
            Assert.Equal(seed.DefaultValue, snapshot.Entries.Single(e => e.Key.Value == seed.Key).Value);
        Assert.Equal("3", ModuleValue(snapshot, "seats.max"));
        Assert.All(
            snapshot.Entries,
            entry =>
                Assert.True(
                    EntitlementValueRules
                        .Check(entry.Key.Value, entry.Value, EntitlementValueRules.PlanEntitlementCodes)
                        .IsSuccess,
                    entry.Key.Value
                )
        );
    }

    [Fact]
    public async Task Override_replaces_the_plan_value_and_paid_add_ons_still_add_on_top()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);
        var (definition, addOn) = BuildSeatsAddOn(tenantId, extraSeats: 2);

        var snapshot = await BuildWithAsync(
            tenantId,
            plan,
            subscription,
            new FakeEntitlementOverrideRepo(Override(tenantId, "seats.max", EntitlementValueType.Int, "10")),
            new FakeTenantAddOnRepo([addOn]),
            new FakeAddOnDefinitionRepository(definition)
        );

        // 10 de la nota (en vez de los 3 del plan) + 2 del add-on pagado.
        var seats = snapshot.Entries.Single(e => e.Key.Value == "seats.max");
        Assert.Equal("12", seats.Value);
        Assert.Equal(EntitlementSource.Override, seats.Source);
    }

    [Fact]
    public async Task Override_can_grant_a_key_the_plan_does_not_have()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);

        var snapshot = await BuildWithAsync(
            tenantId,
            plan,
            subscription,
            new FakeEntitlementOverrideRepo(Override(tenantId, "module.email", EntitlementValueType.Bool, "true"))
        );

        Assert.Equal("true", ModuleValue(snapshot, "module.email"));
    }

    [Theory]
    [InlineData(SubscriptionStatus.Suspended)]
    [InlineData(SubscriptionStatus.Cancelled)]
    [InlineData(SubscriptionStatus.Expired)]
    public async Task Office_that_is_not_paying_does_not_keep_its_overrides(SubscriptionStatus status)
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, status);

        var snapshot = await BuildWithAsync(
            tenantId,
            plan,
            subscription,
            new FakeEntitlementOverrideRepo(
                Override(tenantId, "seats.max", EntitlementValueType.Int, "10"),
                Override(tenantId, "module.email", EntitlementValueType.Bool, "true")
            )
        );

        Assert.Equal("3", ModuleValue(snapshot, "seats.max"));
        Assert.Null(ModuleValue(snapshot, "module.email"));
    }

    [Fact]
    public async Task Expired_override_no_longer_applies()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);
        var grantedAt = DateTime.UtcNow.AddDays(-2);
        var expired = TenantEntitlementOverride
            .Grant(
                tenantId,
                EntitlementKey.Create("seats.max").Value,
                EntitlementValueType.Int,
                "10",
                "r",
                grantedAt.AddDays(1),
                Guid.Empty,
                grantedAt
            )
            .Value;

        var snapshot = await BuildWithAsync(tenantId, plan, subscription, new FakeEntitlementOverrideRepo(expired));

        Assert.Equal("3", ModuleValue(snapshot, "seats.max"));
    }

    private static TenantEntitlementOverride Override(
        Guid tenantId,
        string key,
        EntitlementValueType type,
        string value
    ) =>
        TenantEntitlementOverride
            .Grant(tenantId, EntitlementKey.Create(key).Value, type, value, "r", null, Guid.Empty, DateTime.UtcNow)
            .Value;

    private static string[] Lines(TenantEntitlementSnapshot snapshot) =>
        snapshot
            .Entries.OrderBy(e => e.Key.Value, StringComparer.Ordinal)
            .Select(e => $"{e.Key.Value}|{e.ValueType}|{e.Value}|{e.Status}|{e.Source}|{e.ExpiresAtUtc:O}")
            .ToArray();

    private static async Task<TenantEntitlementSnapshot> BuildWithAsync(
        Guid tenantId,
        SubscriptionPlan plan,
        TenantSubscription subscription,
        FakeEntitlementOverrideRepo overrides,
        FakeTenantAddOnRepo? addOns = null,
        FakeAddOnDefinitionRepository? definitions = null
    )
    {
        var result = await EntitlementSnapshotBuilder.BuildAsync(
            tenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(ModuleCatalog),
            new FakeSeatRepo(),
            addOns ?? new FakeTenantAddOnRepo([]),
            definitions ?? new FakeAddOnDefinitionRepository(),
            overrides,
            new FakeSnapshotRepo(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static (AddOnDefinition Definition, TenantAddOn AddOn) BuildSeatsAddOn(
        Guid tenantId,
        int extraSeats,
        int quantity = 1,
        AddOnMergeStrategy strategy = AddOnMergeStrategy.Sum
    )
    {
        var nowUtc = DateTime.UtcNow;
        var def = AddOnDefinition
            .Create(
                AddOnCode.Create("seats.pack").Value,
                "Seats",
                "Seats",
                "capacity",
                quantity > 1,
                [BillingCycle.Monthly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        def.AddEntitlementDefinition(
            AddOnEntitlementDefinition
                .Create(
                    def.Id,
                    EntitlementKey.Create("seats.max").Value,
                    EntitlementValueType.Int,
                    extraSeats.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    strategy
                )
                .Value
        );
        def.Publish(Guid.Empty, nowUtc);

        var addOn = TenantAddOn
            .Purchase(tenantId, def, quantity, Money.Zero("USD"), BillingCycle.Monthly, true, Guid.Empty, nowUtc)
            .Value;
        return (def, addOn);
    }

    // A-1: con regla Sum, comprar N unidades concede N veces el paquete (se cobra N veces).
    [Fact]
    public async Task Sum_addon_bought_by_quantity_grants_its_amount_once_per_unit()
    {
        var tenantId = Guid.NewGuid();
        var plan = BuildPublishedPlan();
        var subscription = BuildSubscription(tenantId, plan, SubscriptionStatus.Active);
        var (definition, addOn) = BuildSeatsAddOn(tenantId, extraSeats: 2, quantity: 3);

        var snapshot = await BuildWithAsync(
            tenantId,
            plan,
            subscription,
            new FakeEntitlementOverrideRepo(),
            new FakeTenantAddOnRepo([addOn]),
            new FakeAddOnDefinitionRepository(definition)
        );

        // 3 del plan + 3 × 2 del add-on.
        Assert.Equal("9", ModuleValue(snapshot, "seats.max"));
    }

    // Con Max (y Or o Replace) la cantidad no cambia el valor; por eso esos add-ons no se compran por cantidad.
    [Fact]
    public void Max_merge_does_not_multiply_by_quantity()
    {
        var existing = new EntitlementEntry(
            EntitlementKey.Create("seats.max").Value,
            EntitlementValueType.Int,
            "3",
            EntitlementStatus.Active,
            EntitlementSource.Plan,
            ExpiresAtUtc: null
        );

        var merged = EntitlementMerger.MergeAddOnValue(
            existing,
            existing.Key,
            EntitlementValueType.Int,
            "5",
            AddOnMergeStrategy.Max,
            quantity: 3
        );

        Assert.Equal("5", merged.Value);
    }
}
