using System.Reflection;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Controllers;
using TaxVision.Subscription.Api.Controllers.Admin;
using TaxVision.Subscription.Api.Idempotency;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>Escrituras de dinero o de catálogo publicado: reautenticación reciente y, si son POST, Idempotency-Key.</summary>
public sealed class SubscriptionAdminStepUpTests
{
    private static readonly (Type Controller, string Action)[] MoneyWrites =
    [
        (typeof(AdminSubscriptionDiscountController), nameof(AdminSubscriptionDiscountController.Grant)),
        (typeof(AdminSubscriptionDiscountController), nameof(AdminSubscriptionDiscountController.End)),
        (typeof(AdminEntitlementOverridesController), nameof(AdminEntitlementOverridesController.Set)),
        (typeof(AdminEntitlementOverridesController), nameof(AdminEntitlementOverridesController.Remove)),
        (typeof(AdminEntitlementOverridesController), nameof(AdminEntitlementOverridesController.SetFeature)),
        (typeof(AdminEntitlementOverridesController), nameof(AdminEntitlementOverridesController.RemoveFeature)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PublishVersion)),
        (typeof(PlansAdminController), nameof(PlansAdminController.Archive)),
        (typeof(PlansAdminController), nameof(PlansAdminController.Deprecate)),
        (typeof(PlansAdminController), nameof(PlansAdminController.WithdrawFromSale)),
        (typeof(PlansAdminController), nameof(PlansAdminController.SetPrices)),
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.Publish)),
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.Withdraw)),
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.ReturnToSale)),
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.SetPrices)),
        (typeof(SeatsAdminController), nameof(SeatsAdminController.SetPrices)),
        (typeof(SubscriberMigrationsAdminController), nameof(SubscriberMigrationsAdminController.Start)),
        (typeof(PriceMigrationsAdminController), nameof(PriceMigrationsAdminController.StartAddOn)),
        (typeof(PriceMigrationsAdminController), nameof(PriceMigrationsAdminController.StartSeat)),
        (typeof(AdminController), nameof(AdminController.RenewSeat)),
        (typeof(AdminController), nameof(AdminController.RenewAddOn)),
        (typeof(SubscriptionsController), nameof(SubscriptionsController.Suspend)),
        (typeof(SubscriptionsController), nameof(SubscriptionsController.Reactivate)),
        (typeof(SubscriptionsController), nameof(SubscriptionsController.Renew)),
        (typeof(AdminPlanChangeController), nameof(AdminPlanChangeController.Change)),
        (typeof(AdminPeriodExtensionController), nameof(AdminPeriodExtensionController.Extend)),
        (typeof(CommercialSettingsAdminController), nameof(CommercialSettingsAdminController.ChangeMaxPeriodExtension)),
        (typeof(CommercialSettingsAdminController), nameof(CommercialSettingsAdminController.ChangeSalesDiscountCap)),
        (typeof(CapabilitiesAdminController), nameof(CapabilitiesAdminController.Pause)),
        (typeof(CapabilitiesAdminController), nameof(CapabilitiesAdminController.Resume)),
        (typeof(DefaultRateLimitProfileAdminController), nameof(DefaultRateLimitProfileAdminController.Revise)),
        (typeof(PlanRateLimitsAdminController), nameof(PlanRateLimitsAdminController.Upsert)),
    ];

    // Vistas previas: solo calculan, no guardan (las mismas de NotAuditedByDesign).
    private static readonly (Type Controller, string Action)[] Previews =
    [
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.PreviewPrices)),
        (typeof(AddOnsAdminController), nameof(AddOnsAdminController.PreviewWithdraw)),
        (typeof(DefaultRateLimitProfileAdminController), nameof(DefaultRateLimitProfileAdminController.Preview)),
        (typeof(PlanRateLimitsAdminController), nameof(PlanRateLimitsAdminController.Preview)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PreviewArchive)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PreviewDeprecate)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PreviewPrices)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PreviewWithdrawFromSale)),
        (typeof(PriceMigrationsAdminController), nameof(PriceMigrationsAdminController.PreviewAddOn)),
        (typeof(PriceMigrationsAdminController), nameof(PriceMigrationsAdminController.PreviewSeat)),
        (typeof(SeatsAdminController), nameof(SeatsAdminController.PreviewPrices)),
        (typeof(SubscriberMigrationsAdminController), nameof(SubscriberMigrationsAdminController.Preview)),
        (typeof(AdminPlanChangeController), nameof(AdminPlanChangeController.Preview)),
        (typeof(PlansAdminController), nameof(PlansAdminController.PreviewPublishVersion)),
        (typeof(CapabilitiesAdminController), nameof(CapabilitiesAdminController.Preview)),
    ];

    [Fact]
    public void Money_writes_require_recent_authentication()
    {
        var missing = MoneyWrites
            .Select(w => (w, Attribute: Action(w).GetCustomAttribute<RequireRecentAuthenticationAttribute>()))
            .Where(x => x.Attribute is not { Minutes: 10 })
            .Select(x => Name(x.w))
            .ToList();

        Assert.True(
            missing.Count == 0,
            "Sin [RequireRecentAuthentication(Minutes = 10)]:\n  " + string.Join("\n  ", missing)
        );
    }

    [Fact]
    public void Money_posts_accept_an_idempotency_key()
    {
        var posts = MoneyWrites.Where(w => Action(w).GetCustomAttribute<HttpPostAttribute>() is not null).ToList();
        var missing = posts
            .Where(w => Action(w).GetCustomAttribute<AdminIdempotentAttribute>() is null)
            .Select(Name)
            .ToList();

        Assert.Equal(18, posts.Count);
        Assert.True(missing.Count == 0, "POST sin [AdminIdempotent]:\n  " + string.Join("\n  ", missing));
    }

    [Fact]
    public void Only_money_posts_use_the_idempotency_key()
    {
        var writes = MoneyWrites.Select(Action).ToHashSet();
        var extra = typeof(SubscriptionsController)
            .Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            .Where(m => m.GetCustomAttribute<AdminIdempotentAttribute>() is not null)
            .Where(m => !writes.Contains(m) || m.GetCustomAttribute<HttpPostAttribute>() is null)
            .Select(m => $"{m.DeclaringType!.Name}.{m.Name}")
            .ToList();

        Assert.True(extra.Count == 0, "[AdminIdempotent] fuera de la lista:\n  " + string.Join("\n  ", extra));
    }

    [Fact]
    public void Previews_do_not_require_step_up_or_idempotency()
    {
        var marked = Previews
            .Where(p =>
                Action(p).GetCustomAttribute<RequireRecentAuthenticationAttribute>() is not null
                || Action(p).GetCustomAttribute<AdminIdempotentAttribute>() is not null
            )
            .Select(Name)
            .ToList();

        Assert.True(marked.Count == 0, "Vista previa con step-up o idempotencia:\n  " + string.Join("\n  ", marked));
    }

    private static MethodInfo Action((Type Controller, string Action) write) =>
        Assert.Single(
            write.Controller.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.Name == write.Action
        );

    private static string Name((Type Controller, string Action) write) => $"{write.Controller.Name}.{write.Action}";
}
