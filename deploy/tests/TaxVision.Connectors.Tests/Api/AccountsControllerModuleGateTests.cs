using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.RateLimiting;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TaxVision.Connectors.Api.Controllers;
using TaxVision.Connectors.Api.Requests;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Watch;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Api;

/// <summary>
/// PB-03: conectar y reautorizar un buzón exigen el módulo <c>email</c> aunque el permiso se compruebe en el
/// cuerpo del método. Desconectar es una operación de salida: funciona sin el módulo.
/// </summary>
public sealed class AccountsControllerModuleGateTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly Guid AccountId = Guid.NewGuid();

    [Fact]
    public async Task Connecting_without_the_email_module_is_denied()
    {
        var controller = Controller(new FakeMessageBus(), enabledModules: ["documents"]);

        var denial = await Assert.ThrowsAsync<ModuleUnavailableException>(() =>
            controller.Initiate(new InitiateOAuthConnectRequest(ProviderCode.Gmail), CancellationToken.None)
        );
        Assert.Equal("email", denial.Module);
    }

    [Fact]
    public async Task Connecting_a_manual_mailbox_without_the_email_module_is_denied()
    {
        var bus = new FakeMessageBus();
        var controller = Controller(bus, enabledModules: ["documents"]);

        await Assert.ThrowsAsync<ModuleUnavailableException>(() =>
            controller.ConnectManual(ManualRequest(), CancellationToken.None)
        );
        await Assert.ThrowsAsync<ModuleUnavailableException>(() =>
            controller.TestManual(ManualRequest(), CancellationToken.None)
        );
        Assert.Empty(bus.Invoked);
    }

    [Fact]
    public async Task Reauthorizing_without_the_email_module_is_denied()
    {
        var bus = OwnershipBus();
        var controller = Controller(bus, enabledModules: ["documents"]);

        await Assert.ThrowsAsync<ModuleUnavailableException>(() =>
            controller.Reauth(AccountId, CancellationToken.None)
        );
        Assert.DoesNotContain(bus.Invoked, message => message is SetupWatchCommand);
    }

    [Fact]
    public async Task Disconnecting_works_without_the_email_module()
    {
        var bus = OwnershipBus();
        var controller = Controller(bus, enabledModules: ["documents"]);

        var response = await controller.Disconnect(AccountId, CancellationToken.None);

        Assert.IsType<NoContentResult>(response);
        Assert.Contains(bus.Invoked, message => message is DisconnectAccountCommand);
    }

    private static FakeMessageBus OwnershipBus() =>
        new() { InvokeAnyResult = Result.Success(new AccountOwnership(AccountId, IsOffice: true, OwnerUserId: null)) };

    private static ConnectManualAccountRequest ManualRequest() =>
        new(
            "office@example.test",
            null,
            "imap.example.test",
            993,
            true,
            "office",
            "secret",
            "smtp.example.test",
            587,
            true,
            "office",
            "secret",
            AsOffice: true
        );

    private static AccountsController Controller(FakeMessageBus bus, IReadOnlyList<string> enabledModules)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [ModuleGateSettings.EnforceKey] = "true" })
                .Build()
        );
        services.AddSingleton<ITenantEntitlementModulesReader>(new FixedModulesReader(enabledModules));
        services.AddSingleton<ITenantModuleEntitlementsSource, TenantModuleEntitlementsSource>();
        services.AddSingleton<AuthorizationMetrics>();
        services.AddLogging();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("tenant_id", TenantId.ToString()),
                        new Claim("sub", UserId.ToString()),
                        new Claim("actor_type", nameof(ActorType.TenantAdmin)),
                    ],
                    "Bearer"
                )
            ),
        };

        return new AccountsController(bus, new GrantAllPermissions())
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext },
        };
    }

    private sealed class GrantAllPermissions : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(true);
    }

    private sealed class FixedModulesReader(IReadOnlyList<string> modules) : ITenantEntitlementModulesReader
    {
        public Task<IReadOnlyList<string>?> GetEnabledModulesAsync(Guid tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>?>(modules);
    }
}
