using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Mvc.Routing;
using TaxVision.PaymentClient.Api.Controllers;

namespace TaxVision.PaymentClient.Tests.Api;

/// <summary>Cada acción de plataforma de PaymentClient exige exactamente un permiso platform.*.</summary>
public sealed class PaymentClientPlatformPermissionTests
{
    [Theory]
    [InlineData(nameof(PaymentClientAdminController.SearchAllTenants))]
    [InlineData(nameof(PaymentClientAdminController.SearchForTenant))]
    [InlineData(nameof(PaymentClientAdminController.ExportCsv))]
    [InlineData(nameof(PaymentClientAdminController.ListWebhooksNeedingReview))]
    public void Reads_require_billing_read(string action) =>
        Assert.Equal([PlatformPermissions.BillingRead], EffectivePermissions(action));

    [Fact]
    public void Gmv_stats_require_billing_revenue_read() =>
        Assert.Equal(
            [PlatformPermissions.BillingRevenueRead],
            EffectivePermissions(nameof(PaymentClientAdminController.GetStats))
        );

    [Fact]
    public void Republishing_the_paid_signal_requires_payments_client_reprocess() =>
        Assert.Equal(
            [PlatformPermissions.PaymentsClientReprocess],
            EffectivePermissions(nameof(PaymentClientAdminController.RepublishSucceededSignal))
        );

    [Fact]
    public void Republishing_the_paid_signal_requires_recent_authentication_and_a_reason()
    {
        var method = Actions().Single(m => m.Name == nameof(PaymentClientAdminController.RepublishSucceededSignal));

        Assert.Equal(
            10,
            method.GetCustomAttribute<BuildingBlocks.Web.Security.RequireRecentAuthenticationAttribute>()!.Minutes
        );
        Assert.NotNull(
            typeof(PaymentClientAdminController.RepublishTenantPaymentSucceededRequest).GetProperty("Reason")
        );
        Assert.Contains(
            method.GetParameters(),
            p => p.GetCustomAttribute<Microsoft.AspNetCore.Mvc.FromHeaderAttribute>()?.Name == "Idempotency-Key"
        );
    }

    [Fact]
    public void Every_admin_action_requires_a_platform_permission()
    {
        foreach (var action in Actions())
            Assert.All(EffectivePermissions(action.Name), p => Assert.StartsWith("platform.", p));
    }

    private static IEnumerable<MethodInfo> Actions() =>
        typeof(PaymentClientAdminController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttributes<HttpMethodAttribute>(inherit: true).Any());

    private static string[] EffectivePermissions(string action)
    {
        var method = Actions().Single(m => m.Name == action);

        return typeof(PaymentClientAdminController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(method.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy!["perm:".Length..])
            .ToArray();
    }
}
