using System.Reflection;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Wallet.Api.Controllers;
using TaxVision.Wallet.Api.Idempotency;
using TaxVision.Wallet.Application.Platform;

namespace TaxVision.Wallet.Tests.Api;

/// <summary>Wallet de plataforma: solo PlatformAdmin, un permiso por acción y escrituras con reauth e idempotencia.</summary>
public sealed class PlatformWalletControllerTests
{
    public static TheoryData<string, string> Permissions =>
        new()
        {
            { nameof(PlatformWalletController.Get), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.Transactions), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.Summary), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.Spend), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.GetSettings), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.Pricing), PlatformPermissions.WalletRead },
            { nameof(PlatformWalletController.Adjust), PlatformPermissions.WalletAdjust },
            { nameof(PlatformWalletController.Freeze), PlatformPermissions.WalletFreeze },
            { nameof(PlatformWalletController.Unfreeze), PlatformPermissions.WalletFreeze },
            { nameof(PlatformWalletController.UpdateSettings), PlatformPermissions.WalletFreeze },
        };

    public static TheoryData<string> Writes =>
        new()
        {
            nameof(PlatformWalletController.Adjust),
            nameof(PlatformWalletController.Freeze),
            nameof(PlatformWalletController.Unfreeze),
            nameof(PlatformWalletController.UpdateSettings),
        };

    [Fact]
    public void Only_platform_admins_reach_the_controller()
    {
        var actors = typeof(PlatformWalletController).GetCustomAttribute<AllowActorTypesAttribute>();

        Assert.NotNull(actors);
        Assert.Equal([ActorType.PlatformAdmin], actors.ActorTypes);
        Assert.Equal(
            "wallet/platform",
            typeof(PlatformWalletController).GetCustomAttribute<RouteAttribute>()!.Template
        );
    }

    [Theory]
    [MemberData(nameof(Permissions))]
    public void Each_action_requires_its_platform_permission(string action, string permission)
    {
        var declared = Method(action)
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

        Assert.Equal([permission], declared);
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public void Writes_require_recent_authentication_and_honor_the_idempotency_key(string action)
    {
        var stepUp = Method(action).GetCustomAttribute<RequireRecentAuthenticationAttribute>();

        Assert.NotNull(stepUp);
        Assert.Equal(10, stepUp.Minutes);
        Assert.NotNull(Method(action).GetCustomAttribute<AdminIdempotentAttribute>());
    }

    [Fact]
    public void Platform_dtos_do_not_expose_payment_details()
    {
        string[] forbidden =
        [
            "MethodReference",
            "Token",
            "Pan",
            "TaxpayerId",
            "FailureReason",
            "PaymentLabel",
            "OperationKey",
        ];
        Type[] dtos =
        [
            typeof(PlatformWalletView),
            typeof(PlatformLedgerEntryView),
            typeof(PlatformWalletAdjustmentView),
            typeof(PlatformWalletSpendView),
            typeof(PlatformTenantSpendView),
            typeof(WalletPlatformSettingsView),
        ];

        var leaks = dtos.SelectMany(t => t.GetProperties().Select(p => $"{t.Name}.{p.Name}"))
            .Where(name => forbidden.Any(f => name.Split('.')[1].Contains(f, StringComparison.Ordinal)))
            .ToList();

        Assert.Empty(leaks);
    }

    private static MethodInfo Method(string name) =>
        typeof(PlatformWalletController).GetMethod(name, BindingFlags.Public | BindingFlags.Instance)!;
}
