using System.Reflection;
using BuildingBlocks.Web.Security;
using TaxVision.Auth.Api.Controllers;
using TaxVision.Auth.Api.Idempotency;

namespace TaxVision.Auth.Tests.Api;

/// <summary>
/// V2-F3-L05: cancelar un onboarding con reembolso mueve dinero real, así que pide una reautenticación reciente y
/// respeta <c>Idempotency-Key</c>. El resto de las acciones del controlador no cambia.
/// </summary>
public sealed class OnboardingAdminStepUpTests
{
    [Fact]
    public void Money_writes_require_recent_authentication()
    {
        var stepUp = typeof(OnboardingAdminController)
            .GetMethod(nameof(OnboardingAdminController.CancelAndRefund))!
            .GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(stepUp);
        Assert.Equal(10, stepUp.Minutes);
        Assert.Null(typeof(OnboardingAdminController).GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }

    [Fact]
    public void Cancel_and_refund_honors_the_idempotency_key()
    {
        Assert.NotNull(
            typeof(OnboardingAdminController)
                .GetMethod(nameof(OnboardingAdminController.CancelAndRefund))!
                .GetCustomAttribute<AdminIdempotentAttribute>()
        );
    }
}
