using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Catalog.Revisions;
using TaxVision.Subscription.Application.Subscriptions.IntegrationEvents;
using TaxVision.Subscription.Domain.AddOns;
using TaxVision.Subscription.Domain.Catalog;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.Plans;
using TaxVision.Subscription.Domain.Subscriptions;
using TaxVision.Subscription.Domain.ValueObjects;

namespace TaxVision.Subscription.Tests.TestDoubles;

/// <summary>Planes, módulos y oficinas como los de hoy, para las pruebas de la matriz comercial (Inv. 04 F8–F11).</summary>
public static class CommercialCatalogFixture
{
    public static readonly string[] CommercialModules = ["email", "meetings", "campaigns", "financial_insights"];

    /// <summary>Plan publicado con sus términos, módulos y las claves de plataforma completas.</summary>
    public static SubscriptionPlan Plan(
        string code,
        decimal monthly = 99m,
        decimal yearly = 999m,
        bool onSale = false,
        int seats = 3,
        long storageGb = 5,
        params string[] modules
    )
    {
        var nowUtc = DateTime.UtcNow;
        var plan = SubscriptionPlan
            .Create(PlanCode.Create(code).Value, code, $"{code} plan", PlanTier.Pro, Guid.Empty, nowUtc)
            .Value;
        var version = SubscriptionPlanVersion.Create(plan.Id, 1, 14, [BillingCycle.Monthly, BillingCycle.Yearly]).Value;
        Entitlement(version, "seats.max", EntitlementValueType.Int, seats.ToString());
        Entitlement(
            version,
            "storage.max_bytes",
            EntitlementValueType.Long,
            (storageGb * 1024 * 1024 * 1024).ToString()
        );
        Entitlement(version, "invitations.max_pending", EntitlementValueType.Int, "40");
        foreach (var module in modules.Length == 0 ? ["customers"] : modules.Prepend("customers"))
            version.AddFeature(
                PlanFeature.Create(version.Id, EntitlementKey.Create($"module.{module}").Value, true, module).Value
            );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Monthly, 1, null, Money.Create(monthly, "USD").Value).Value
        );
        version.AddPriceTier(
            PlanPriceTier.Create(version.Id, BillingCycle.Yearly, 1, null, Money.Create(yearly, "USD").Value).Value
        );
        plan.AddVersion(version, Guid.Empty, nowUtc);
        plan.PublishVersion(version.Id, nowUtc, Guid.Empty, nowUtc);
        if (onSale)
            plan.PutOnSale(Guid.Empty, nowUtc);
        plan.ClearDomainEvents();
        return plan;
    }

    public static Module[] Modules(params Module[] extra)
    {
        Module Commercial(string code, decimal price)
        {
            var module = Module.Create(code, code, code).Value;
            module.MarkAsCommercial();
            module.SetAsAddon(price, price * 10);
            return module;
        }

        return
        [
            Module.Create("customers", "Customers", "Customer directory.").Value,
            .. CommercialModules.Select(code => Commercial(code, 29m)),
            Commercial("mileage", 19m),
            .. extra,
        ];
    }

    public static TenantSubscription ActiveOn(SubscriptionPlan plan, SubscriptionPlanVersion? version = null)
    {
        var nowUtc = DateTime.UtcNow;
        var subscription = TenantSubscription
            .ActivateImmediately(
                Guid.NewGuid(),
                plan,
                version ?? plan.GetPublishedVersion()!,
                BillingCycle.Monthly,
                nowUtc,
                nowUtc.AddDays(30),
                Guid.Empty,
                nowUtc
            )
            .Value;
        subscription.ClearDomainEvents();
        return subscription;
    }

    public static Task<Result<string>> ApplyAsync(
        ICatalogRevision revision,
        SubscriptionPlan[] plans,
        TenantSubscription[]? subscriptions = null,
        Module[]? modules = null,
        FakeAddOnDefinitionRepository? addOns = null,
        InMemoryCatalogAuditLog? audit = null,
        FakeEntitlementOverrideRepo? overrides = null,
        InMemorySubscriberMigrationRepo? migrations = null
    ) =>
        revision.ApplyAsync(
            new CatalogRevisionContext(
                new InMemoryPlanRepo(plans),
                new InMemoryPlanSubscriptions(subscriptions ?? []),
                new SubscriptionOptions { DefaultPlanCode = "enterprise" },
                audit ?? new InMemoryCatalogAuditLog(),
                new FakeSubscriptionAuditLogWriter(),
                CatalogAuditActor.Deploy(revision.Id),
                DateTime.UtcNow
            )
            {
                Modules = new FakeModuleRepo(modules ?? Modules()),
                AddOns = addOns,
                Overrides = overrides,
                Migrations = migrations ?? new InMemorySubscriberMigrationRepo(),
            },
            CancellationToken.None
        );

    /// <summary>Add-on espejo de un módulo vendible, publicado, como lo crea el reconciliador.</summary>
    public static AddOnDefinition ModuleShadow(string moduleCode, decimal monthly = 19m)
    {
        var nowUtc = DateTime.UtcNow;
        var definition = AddOnDefinition
            .Create(
                AddOnCode.Create($"module-addon-{moduleCode}").Value,
                moduleCode,
                moduleCode,
                "module",
                false,
                [BillingCycle.Monthly, BillingCycle.Yearly],
                Guid.Empty,
                nowUtc
            )
            .Value;
        definition.AddFeature(
            AddOnFeature.Create(definition.Id, EntitlementKey.Create($"module.{moduleCode}").Value, true).Value
        );
        definition.AddPriceTier(
            AddOnPriceTier
                .Create(definition.Id, BillingCycle.Monthly, 1, null, Money.Create(monthly, "USD").Value)
                .Value
        );
        definition.AddPriceTier(
            AddOnPriceTier
                .Create(definition.Id, BillingCycle.Yearly, 1, null, Money.Create(monthly * 10, "USD").Value)
                .Value
        );
        definition.Publish(Guid.Empty, nowUtc);
        return definition;
    }

    /// <summary>Un add-on del catálogo comercial, ya publicado (como lo deja el PlatformAdmin).</summary>
    public static AddOnDefinition Published(string code)
    {
        var definition = CommercialAddOnCatalog.All.Single(item => item.Code == code).BuildDraft(DateTime.UtcNow).Value;
        definition.Publish(Guid.Empty, DateTime.UtcNow);
        return definition;
    }

    /// <summary>Valores de una edición como los ve la oficina (edición + plataforma + módulos base).</summary>
    public static IReadOnlyDictionary<string, string> Values(
        SubscriptionPlanVersion version,
        Module[]? modules = null
    ) =>
        ContractedEntitlementPolicy
            .BaseEntries(version, modules ?? Modules(), grantsAccess: true)
            .Value.ToDictionary(pair => pair.Key, pair => pair.Value.Value, StringComparer.Ordinal);

    public static string? Value(SubscriptionPlanVersion version, string key) =>
        version.Entitlements.FirstOrDefault(entitlement => entitlement.Key.Value == key)?.DefaultValue;

    public static SubscriptionPlanVersion Draft(SubscriptionPlan plan) =>
        plan.Versions.Single(version => version.Status == PlanVersionStatus.Draft);

    private static void Entitlement(
        SubscriptionPlanVersion version,
        string key,
        EntitlementValueType type,
        string value
    ) =>
        version.AddEntitlementDefinition(
            PlanEntitlementDefinition.Create(version.Id, EntitlementKey.Create(key).Value, type, value, key).Value
        );
}
