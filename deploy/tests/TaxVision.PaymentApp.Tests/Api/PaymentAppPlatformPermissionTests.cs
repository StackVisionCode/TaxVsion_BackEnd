using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.PaymentApp.Api.Controllers;

namespace TaxVision.PaymentApp.Tests.Api;

/// <summary>Cada acción de plataforma de PaymentApp exige exactamente un permiso platform.*.</summary>
public sealed class PaymentAppPlatformPermissionTests
{
    [Theory]
    [InlineData(nameof(PaymentAppAdminController.SearchAllTenants))]
    [InlineData(nameof(PaymentAppAdminController.SearchForTenant))]
    [InlineData(nameof(PaymentAppAdminController.ExportCsv))]
    [InlineData(nameof(PaymentAppAdminController.ListForReview))]
    [InlineData(nameof(PaymentAppAdminController.GetOnboardingPaymentMethods))]
    [InlineData(nameof(PaymentAppAdminController.GetPaymentStats))]
    [InlineData(nameof(PaymentAppAdminController.GetPayment))]
    [InlineData(nameof(PaymentAppAdminController.GetReceiptUrl))]
    [InlineData(nameof(PaymentAppAdminController.GetPaymentAudit))]
    [InlineData(nameof(PaymentAppAdminController.GetTenantPaymentMethods))]
    [InlineData(nameof(PaymentAppAdminController.ListFailedWebhooks))]
    public void Reads_require_billing_read(string action) =>
        Assert.Equal([PlatformPermissions.BillingRead], EffectivePermissions(action));

    [Fact]
    public void Collected_revenue_requires_billing_revenue_read() =>
        Assert.Equal(
            [PlatformPermissions.BillingRevenueRead],
            EffectivePermissions(nameof(PaymentAppAdminController.GetCollectedRevenue))
        );

    [Fact]
    public void Refund_requires_billing_refunds_manage() =>
        Assert.Equal(
            [PlatformPermissions.BillingRefundsManage],
            EffectivePermissions(nameof(PaymentAppAdminController.Refund))
        );

    [Fact]
    public void Onboarding_method_availability_requires_payment_methods_manage() =>
        Assert.Equal(
            [PlatformPermissions.BillingPaymentMethodsManage],
            EffectivePermissions(nameof(PaymentAppAdminController.SetOnboardingPaymentMethodAvailability))
        );

    [Theory]
    [InlineData(nameof(PaymentAppAdminController.ResolveReview))]
    [InlineData(nameof(PaymentAppAdminController.RepublishOnboardingResult))]
    [InlineData(nameof(PaymentAppAdminController.CancelPayment))]
    [InlineData(nameof(PaymentAppAdminController.RetryPayment))]
    [InlineData(nameof(PaymentAppAdminController.SetLegalHold))]
    [InlineData(nameof(PaymentAppAdminController.ReprocessWebhook))]
    public void Payment_operations_require_billing_payments_manage(string action) =>
        Assert.Equal([PlatformPermissions.BillingPaymentsManage], EffectivePermissions(action));

    [Theory]
    [InlineData(nameof(PaymentAppAdminController.CancelPayment))]
    [InlineData(nameof(PaymentAppAdminController.RetryPayment))]
    [InlineData(nameof(PaymentAppAdminController.SetLegalHold))]
    [InlineData(nameof(PaymentAppAdminController.ReprocessWebhook))]
    public void Charge_actions_require_recent_authentication(string action)
    {
        var reauth = Actions().Single(m => m.Name == action).GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(reauth);
        Assert.Equal(10, reauth.Minutes);
    }

    [Theory]
    [InlineData(nameof(PaymentAppAdminController.CancelPayment))]
    [InlineData(nameof(PaymentAppAdminController.RetryPayment))]
    [InlineData(nameof(PaymentAppAdminController.ReprocessWebhook))]
    public void Cancel_and_retry_take_an_idempotency_key(string action) =>
        Assert.Contains(
            Actions().Single(m => m.Name == action).GetParameters(),
            p => p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.FromHeaderAttribute>()?.Name == "Idempotency-Key"
        );

    [Fact]
    public void Every_admin_action_requires_a_platform_permission()
    {
        foreach (var action in Actions())
            Assert.All(EffectivePermissions(action.Name), p => Assert.StartsWith("platform.", p));
    }

    private static IEnumerable<MethodInfo> Actions() =>
        typeof(PaymentAppAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());

    private static string[] EffectivePermissions(string action)
    {
        var method = Actions().Single(m => m.Name == action);

        return typeof(PaymentAppAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(method.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy!["perm:".Length..])
            .ToArray();
    }
}
