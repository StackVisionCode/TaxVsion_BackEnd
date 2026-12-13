using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.Subscription.Api.Controllers;
using TaxVision.Subscription.Api.Controllers.Admin;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>
/// V2-F6-L01: cada endpoint de plataforma de Subscription exige exactamente un permiso fino (el de la clase y el del
/// método se exigen juntos, así que se cuentan los dos). Publicar va separado de editar.
/// </summary>
public sealed class SubscriptionPlatformPermissionTests
{
    [Theory]
    [InlineData(typeof(AddOnsAdminController), "QuotaModes")]
    [InlineData(typeof(AddOnsAdminController), "List")]
    [InlineData(typeof(CatalogAuditAdminController), "List")]
    [InlineData(typeof(ModulesAdminController), "List")]
    [InlineData(typeof(CapabilitiesAdminController), "List")]
    [InlineData(typeof(PlansAdminController), "List")]
    [InlineData(typeof(PriceMigrationsAdminController), "Get")]
    [InlineData(typeof(SeatsAdminController), "GetPrices")]
    [InlineData(typeof(SubscriberMigrationsAdminController), "Get")]
    [InlineData(typeof(CommercialListingsAdminController), "ListSubscriberMigrations")]
    [InlineData(typeof(CommercialListingsAdminController), "ListPriceMigrations")]
    [InlineData(typeof(CommercialListingsAdminController), "ListCatalogRevisions")]
    [InlineData(typeof(CommercialListingsAdminController), "GetAddOn")]
    public void Catalog_reads_require_catalog_read(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.CatalogRead);

    [Theory]
    [InlineData(typeof(AddOnsAdminController), "CreateQuota")]
    [InlineData(typeof(AddOnsAdminController), "UpdateDraft")]
    [InlineData(typeof(AddOnsAdminController), "CreateFeature")]
    [InlineData(typeof(AddOnsAdminController), "PreviewWithdraw")]
    [InlineData(typeof(AddOnsAdminController), "Withdraw")]
    [InlineData(typeof(AddOnsAdminController), "ReturnToSale")]
    [InlineData(typeof(AddOnsAdminController), "SetLabels")]
    [InlineData(typeof(PlansAdminController), "Create")]
    [InlineData(typeof(PlansAdminController), "UpdateMetadata")]
    [InlineData(typeof(PlansAdminController), "SetModules")]
    [InlineData(typeof(PlansAdminController), "ReplaceDraft")]
    [InlineData(typeof(PlansAdminController), "CreateDraft")]
    [InlineData(typeof(PlansAdminController), "SetLabels")]
    [InlineData(typeof(PlansAdminController), "PreviewDeprecate")]
    [InlineData(typeof(PlansAdminController), "Deprecate")]
    [InlineData(typeof(PlansAdminController), "PreviewArchive")]
    [InlineData(typeof(PlansAdminController), "Archive")]
    [InlineData(typeof(PlansAdminController), "PutOnSale")]
    [InlineData(typeof(PlansAdminController), "PreviewWithdrawFromSale")]
    [InlineData(typeof(PlansAdminController), "WithdrawFromSale")]
    [InlineData(typeof(PlansAdminController), "SetRank")]
    [InlineData(typeof(PlansAdminController), "SetFeatured")]
    public void Catalog_edits_require_catalog_manage(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.CatalogManage);

    /// <summary>Afectan a todas las oficinas: son de Owner, Administrator y Engineering, no de Ventas.</summary>
    [Theory]
    [InlineData(typeof(DefaultRateLimitProfileAdminController), "Get")]
    [InlineData(typeof(DefaultRateLimitProfileAdminController), "Preview")]
    [InlineData(typeof(DefaultRateLimitProfileAdminController), "Revise")]
    [InlineData(typeof(PlanRateLimitsAdminController), "List")]
    [InlineData(typeof(PlanRateLimitsAdminController), "Preview")]
    [InlineData(typeof(PlanRateLimitsAdminController), "Upsert")]
    [InlineData(typeof(CapabilitiesAdminController), "Preview")]
    [InlineData(typeof(CapabilitiesAdminController), "Pause")]
    [InlineData(typeof(CapabilitiesAdminController), "Resume")]
    [InlineData(typeof(ModulesAdminController), "Update")]
    [InlineData(typeof(ModulesAdminController), "SetLabels")]
    [InlineData(typeof(ModulesAdminController), "Create")]
    public void Platform_wide_limits_require_quota_policy_manage(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.QuotaPolicyManage);

    [Theory]
    [InlineData(typeof(AddOnsAdminController), "Publish")]
    [InlineData(typeof(AddOnsAdminController), "SetPrices")]
    [InlineData(typeof(AddOnsAdminController), "PreviewPrices")]
    [InlineData(typeof(PlansAdminController), "PublishVersion")]
    [InlineData(typeof(PlansAdminController), "PreviewPublishVersion")]
    [InlineData(typeof(PlansAdminController), "SetPrices")]
    [InlineData(typeof(PlansAdminController), "PreviewPrices")]
    [InlineData(typeof(PriceMigrationsAdminController), "PreviewAddOn")]
    [InlineData(typeof(PriceMigrationsAdminController), "StartAddOn")]
    [InlineData(typeof(PriceMigrationsAdminController), "PreviewSeat")]
    [InlineData(typeof(PriceMigrationsAdminController), "StartSeat")]
    [InlineData(typeof(PriceMigrationsAdminController), "Cancel")]
    [InlineData(typeof(SeatsAdminController), "SetPrices")]
    [InlineData(typeof(SeatsAdminController), "PreviewPrices")]
    [InlineData(typeof(SubscriberMigrationsAdminController), "Preview")]
    [InlineData(typeof(SubscriberMigrationsAdminController), "Start")]
    [InlineData(typeof(SubscriberMigrationsAdminController), "Cancel")]
    [InlineData(typeof(CommercialSettingsAdminController), "ChangeSalesDiscountCap")]
    public void Publishing_and_prices_require_pricing_publish(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.PricingPublish);

    [Theory]
    [InlineData(typeof(AdminBillingHoldsController), "GetBillingHolds")]
    [InlineData(typeof(AdminController), "GetUpcomingRenewals")]
    [InlineData(typeof(AdminController), "GetExpiredSeats")]
    [InlineData(typeof(AdminController), "GetPastDueSubscriptions")]
    [InlineData(typeof(AdminEntitlementOverridesController), "List")]
    [InlineData(typeof(AdminOverridesController), "List")]
    [InlineData(typeof(AdminSubscriptionDiscountController), "Get")]
    [InlineData(typeof(AdminTenantConfigurationController), "EffectiveConfiguration")]
    [InlineData(typeof(CommercialSettingsAdminController), "Get")]
    [InlineData(typeof(CommercialListingsAdminController), "SearchOverrides")]
    [InlineData(typeof(CommercialListingsAdminController), "ListActiveDiscounts")]
    public void Office_reads_require_subscriptions_read(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.SubscriptionsRead);

    [Fact]
    public void Usage_requires_tenants_usage_read() =>
        AssertSinglePermission(
            typeof(AdminTenantConfigurationController),
            "Usage",
            PlatformPermissions.TenantsUsageRead
        );

    [Fact]
    public void Commercial_metrics_require_metrics_commercial_read() =>
        AssertSinglePermission(
            typeof(CommercialMetricsAdminController),
            "Get",
            PlatformPermissions.MetricsCommercialRead
        );

    [Fact]
    public void Near_limit_requires_usage_global_read() =>
        AssertSinglePermission(typeof(AdminUsageController), "NearLimit", PlatformPermissions.UsageGlobalRead);

    [Fact]
    public void Global_usage_requires_usage_global_read() =>
        AssertSinglePermission(typeof(AdminUsageController), "Global", PlatformPermissions.UsageGlobalRead);

    [Theory]
    [InlineData(typeof(AdminEntitlementOverridesController), "Set")]
    [InlineData(typeof(AdminEntitlementOverridesController), "Remove")]
    [InlineData(typeof(AdminEntitlementOverridesController), "RemoveWithReason")]
    public void Overrides_require_overrides_manage(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.SubscriptionsOverridesManage);

    [Theory]
    [InlineData(typeof(AdminSubscriptionDiscountController), "Grant")]
    [InlineData(typeof(AdminSubscriptionDiscountController), "End")]
    [InlineData(typeof(AdminSubscriptionDiscountController), "EndWithReason")]
    public void Discounts_require_discounts_manage(Type controller, string action) =>
        AssertSinglePermission(controller, action, PlatformPermissions.SubscriptionsDiscountsManage);

    [Fact]
    public void Period_extension_requires_extensions_manage() =>
        AssertSinglePermission(
            typeof(AdminPeriodExtensionController),
            "Extend",
            PlatformPermissions.SubscriptionsExtensionsManage
        );

    [Theory]
    [InlineData(typeof(AdminController), "RecalculateEntitlements")]
    [InlineData(typeof(AdminController), "RenewSeat")]
    [InlineData(typeof(AdminController), "RenewAddOn")]
    [InlineData(typeof(AdminController), "RecalculateEntitlementsForPlan")]
    [InlineData(typeof(AdminController), "RecalculateEntitlementsForAllPlans")]
    [InlineData(typeof(SubscriptionsController), "Suspend")]
    [InlineData(typeof(SubscriptionsController), "Reactivate")]
    [InlineData(typeof(SubscriptionsController), "Renew")]
    [InlineData(typeof(AdminPlanChangeController), "Preview")]
    [InlineData(typeof(AdminPlanChangeController), "Change")]
    [InlineData(typeof(CommercialSettingsAdminController), "ChangeMaxPeriodExtension")]
    public void Suspend_reactivate_renew_and_recalculations_require_subscriptions_manage(
        Type controller,
        string action
    ) => AssertSinglePermission(controller, action, PlatformPermissions.SubscriptionsManage);

    /// <summary>Ninguna acción de los controladores de plataforma queda con dos permisos o con los viejos.</summary>
    [Fact]
    public void Every_admin_action_has_exactly_one_permission()
    {
        var offenders = typeof(AdminController)
            .Assembly.GetTypes()
            .Where(type => type.Namespace == typeof(AdminController).Namespace && type.IsSubclassOf(typeof(object)))
            .SelectMany(controller => Actions(controller).Select(action => (controller, action)))
            .Where(pair => EffectivePermissions(pair.controller, pair.action).Length != 1)
            .Select(pair => $"{pair.controller.Name}.{pair.action.Name}")
            .ToArray();

        Assert.Empty(offenders);
    }

    private static void AssertSinglePermission(Type controller, string action, string permission) =>
        Assert.Equal([permission], EffectivePermissions(controller, Actions(controller).Single(m => m.Name == action)));

    private static string[] EffectivePermissions(Type controller, MethodInfo action) =>
        controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(action.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(attribute => attribute.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private static IEnumerable<MethodInfo> Actions(Type controller) =>
        controller
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => method.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());
}
