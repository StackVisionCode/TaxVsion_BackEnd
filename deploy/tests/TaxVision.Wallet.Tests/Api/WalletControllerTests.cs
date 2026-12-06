using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Wallet.Api.Controllers;
using Xunit;

namespace TaxVision.Wallet.Tests.Api;

/// <summary>Publicar la lista de precios de Wallet exige su permiso de plataforma.</summary>
public sealed class WalletControllerTests
{
    [Fact]
    public void Publish_pricing_requires_wallet_pricing_publish()
    {
        var permissions = typeof(WalletController)
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(
                typeof(WalletController)
                    .GetMethod(nameof(WalletController.PublishPricing))!
                    .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            )
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

        Assert.Equal([PlatformPermissions.WalletPricingPublish], permissions);
    }
}
