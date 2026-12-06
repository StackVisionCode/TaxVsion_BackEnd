using TaxVision.Subscription.Application.Entitlements;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Una capacidad en pausa queda apagada en la foto, venga del plan, de una excepción o de un add-on.</summary>
public sealed class EntitlementSnapshotCapabilityPauseTests
{
    private static readonly Guid TenantId = Guid.NewGuid();

    [Fact]
    public async Task A_paused_capability_is_off_whatever_gives_it()
    {
        var snapshot = await BuildAsync(
            InMemoryCapabilityAvailability.WithPaused("module.documents", "module.email", "access.crm_mobile")
        );

        foreach (var key in new[] { "module.documents", "module.email", "access.crm_mobile" })
        {
            var entry = Entry(snapshot, key);
            Assert.Equal("False", entry.Value);
            Assert.Equal(EntitlementStatus.Suspended, entry.Status);
        }
    }

    [Fact]
    public async Task The_summary_names_the_paused_keys_for_the_fronts()
    {
        var snapshot = await BuildAsync(InMemoryCapabilityAvailability.WithPaused("access.crm_mobile"));

        var summary = TaxVision.Subscription.Application.Entitlements.Queries.EntitlementSummaryMapper.ToResponse(
            snapshot
        );

        Assert.Equal(["access.crm_mobile"], summary.PausedKeys);
    }

    [Fact]
    public async Task A_paused_capability_nobody_gives_is_written_off_so_it_never_reads_as_open()
    {
        var snapshot = await BuildAsync(InMemoryCapabilityAvailability.WithPaused("access.client_mobile"));

        Assert.Equal("False", Entry(snapshot, "access.client_mobile").Value);
    }

    [Fact]
    public async Task Without_pauses_the_snapshot_is_the_same_as_before()
    {
        var withoutRepository = await BuildAsync(capabilities: null);
        var withNothingPaused = await BuildAsync(new InMemoryCapabilityAvailability());

        Assert.Equal(Lines(withoutRepository), Lines(withNothingPaused));
        Assert.Equal("true", Entry(withNothingPaused, "access.crm_mobile").Value);
        Assert.DoesNotContain(withNothingPaused.Entries, entry => entry.Status == EntitlementStatus.Suspended);
    }

    [Fact]
    public async Task A_paused_add_on_grants_nothing()
    {
        var snapshot = await BuildAsync(new InMemoryCapabilityAvailability(), pauseAddOn: true);

        Assert.DoesNotContain(snapshot.Entries, entry => entry.Key.Value == "module.email");
    }

    private static async Task<TenantEntitlementSnapshot> BuildAsync(
        InMemoryCapabilityAvailability? capabilities,
        bool pauseAddOn = false
    )
    {
        var plan = Plan();
        var subscription = TenantSubscription
            .ActivateImmediately(
                TenantId,
                plan,
                plan.GetPublishedVersion()!,
                BillingCycle.Monthly,
                DateTime.UtcNow.AddDays(-10),
                DateTime.UtcNow.AddDays(20),
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;
        var (definition, addOn) = EmailAddOn();
        if (pauseAddOn)
            addOn.Pause(Guid.Empty, DateTime.UtcNow);
        var crmOverride = TenantEntitlementOverride
            .Grant(
                TenantId,
                EntitlementKey.Create("access.crm_mobile").Value,
                EntitlementValueType.Bool,
                "true",
                "r",
                null,
                Guid.Empty,
                DateTime.UtcNow
            )
            .Value;

        var result = await EntitlementSnapshotBuilder.BuildAsync(
            TenantId,
            new FakeSubscriptionRepo(subscription),
            new FakePlanRepo(plan),
            new FakeModuleRepo(Modules()),
            new FakeSeatRepo(),
            new FakeTenantAddOnRepo([addOn]),
            new FakeAddOnDefinitionRepository(definition),
            new FakeEntitlementOverrideRepo(crmOverride),
            new FakeSnapshotRepo(),
            CancellationToken.None,
            capabilities: capabilities
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    private static EntitlementEntry Entry(TenantEntitlementSnapshot snapshot, string key) =>
        Assert.Single(snapshot.Entries, entry => entry.Key.Value == key);

    private static string[] Lines(TenantEntitlementSnapshot snapshot) =>
        [
            .. snapshot
                .Entries.OrderBy(e => e.Key.Value, StringComparer.Ordinal)
                .Select(e => $"{e.Key.Value}|{e.Value}|{e.Status}|{e.Source}"),
        ];

    private static Module[] Modules()
    {
        var email = Module.Create("email", "email", "email").Value;
        email.MarkAsCommercial();
        return [Module.Create("documents", "Documents", "Documents").Value, email];
    }

    private static SubscriptionPlan Plan()
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create("starter").Value, "Starter", "Starter plan", PlanTier.Starter, Guid.Empty, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly]).Value;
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

    private static (AddOnDefinition Definition, TenantAddOn AddOn) EmailAddOn()
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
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
        definition.AddFeature(
            AddOnFeature.Create(definition.Id, EntitlementKey.Create("module.email").Value, true).Value
        );
        definition.Publish(Guid.Empty, nowUtc);
        var addOn = TenantAddOn
            .Purchase(TenantId, definition, 1, Money.Zero("USD"), BillingCycle.Monthly, true, Guid.Empty, nowUtc)
            .Value;
        return (definition, addOn);
    }
}
