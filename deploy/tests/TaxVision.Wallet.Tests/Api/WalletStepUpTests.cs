using System.Reflection;
using BuildingBlocks.Web.Security;
using TaxVision.Wallet.Api.Controllers;
using Xunit;

namespace TaxVision.Wallet.Tests.Api;

/// <summary>Publicar tarifas pide una reautenticación reciente; la estimación (vista previa) no.</summary>
public sealed class WalletStepUpTests
{
    [Theory]
    [InlineData(nameof(WalletController.PublishPricing))]
    public void Money_writes_require_recent_authentication(string action)
    {
        var stepUp = typeof(WalletController)
            .GetMethod(action)!
            .GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(stepUp);
        Assert.Equal(10, stepUp.Minutes);
    }

    [Theory]
    [InlineData(nameof(WalletController.Estimate))]
    [InlineData(nameof(WalletController.GetRates))]
    public void Previews_and_reads_do_not_require_recent_authentication(string action)
    {
        Assert.Null(
            typeof(WalletController).GetMethod(action)!.GetCustomAttribute<RequireRecentAuthenticationAttribute>()
        );
        Assert.Null(typeof(WalletController).GetCustomAttribute<RequireRecentAuthenticationAttribute>());
    }
}
