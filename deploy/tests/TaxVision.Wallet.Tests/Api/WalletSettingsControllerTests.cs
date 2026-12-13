using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Wallet.Api.Controllers;

namespace TaxVision.Wallet.Tests.Api;

// F1-02 (PW-04): la recarga automática cobra la tarjeta de la oficina; solo la enciende un administrador de la oficina.
public sealed class WalletSettingsControllerTests
{
    [Fact]
    public void Only_an_office_administrator_turns_on_auto_recharge()
    {
        var actors = typeof(WalletSettingsController)
            .GetMethod(nameof(WalletSettingsController.EnableAutoRecharge))!
            .GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(actors);
        Assert.Equal([ActorType.TenantAdmin], actors.ActorTypes);
    }

    [Fact]
    public void Anyone_with_wallet_manage_can_still_turn_it_off()
    {
        var actors = typeof(WalletSettingsController)
            .GetMethod(nameof(WalletSettingsController.DisableAutoRecharge))!
            .GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.Null(actors);
    }
}
