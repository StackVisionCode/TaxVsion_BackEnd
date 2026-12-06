using System.Reflection;
using BuildingBlocks.Web.Security;
using TaxVision.PaymentApp.Api.Controllers;

namespace TaxVision.PaymentApp.Tests.Api;

/// <summary>Las escrituras de dinero de plataforma piden una reautenticación de hace 10 minutos o menos.</summary>
public sealed class PaymentAppAdminStepUpTests
{
    [Theory]
    [InlineData(nameof(PaymentAppAdminController.Refund))]
    [InlineData(nameof(PaymentAppAdminController.SetOnboardingPaymentMethodAvailability))]
    public void Money_writes_require_recent_authentication(string action)
    {
        var method = typeof(PaymentAppAdminController).GetMethod(action)!;

        var stepUp = method.GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(stepUp);
        Assert.Equal(10, stepUp.Minutes);
    }

    [Theory]
    [InlineData(nameof(PaymentAppAdminController.GetOnboardingPaymentMethods))]
    [InlineData(nameof(PaymentAppAdminController.SearchAllTenants))]
    [InlineData(nameof(PaymentAppAdminController.ListForReview))]
    public void Reads_do_not_require_recent_authentication(string action)
    {
        var method = typeof(PaymentAppAdminController).GetMethod(action)!;

        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Null(typeof(PaymentAppAdminController).GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }
}
