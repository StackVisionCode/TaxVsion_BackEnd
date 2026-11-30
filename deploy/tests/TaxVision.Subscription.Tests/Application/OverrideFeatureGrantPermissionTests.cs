using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Subscription.Api.Controllers.Admin;
using TaxVision.Subscription.Application.Entitlements.Overrides;
using TaxVision.Subscription.Domain.Entitlements;
using TaxVision.Subscription.Domain.ValueObjects;
using TaxVision.Subscription.Tests.TestDoubles;
using Wolverine;
using Xunit;

namespace TaxVision.Subscription.Tests.Application;

/// <summary>Conceder o quitar una feature o un módulo por excepción exige el permiso propio, no basta el de plataforma.</summary>
public sealed class OverrideFeatureGrantPermissionTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Admin = Guid.NewGuid();

    [Theory]
    [InlineData("module.signature", "true")]
    [InlineData("communication.recording_enabled", "false")]
    [InlineData("signature.purge_allowed", "true")]
    public async Task Without_the_permission_a_feature_is_not_granted(string key, string value)
    {
        var overrides = new FakeEntitlementOverrideRepo();
        var unitOfWork = new FakeUnitOfWork();

        var result = await SetAsync(overrides, unitOfWork, key, value, canGrantFeatures: false);

        Assert.Equal("EntitlementOverride.FeatureGrantNotPermitted", result.Error.Code);
        Assert.Equal(key, result.Error.Params!["key"]);
        Assert.Empty(overrides.Items);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task With_the_permission_the_module_is_granted()
    {
        var overrides = new FakeEntitlementOverrideRepo();

        var result = await SetAsync(
            overrides,
            new FakeUnitOfWork(),
            "module.signature",
            "true",
            canGrantFeatures: true
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Single(overrides.Items);
    }

    [Fact]
    public async Task A_numeric_limit_does_not_need_the_permission()
    {
        var result = await SetAsync(
            new FakeEntitlementOverrideRepo(),
            new FakeUnitOfWork(),
            "seats.max",
            "10",
            canGrantFeatures: false
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
    }

    [Fact]
    public async Task Without_the_permission_a_granted_module_is_not_removed()
    {
        var granted = TenantEntitlementOverride
            .Grant(
                Tenant,
                EntitlementKey.Create("module.signature").Value,
                EntitlementValueType.Bool,
                "true",
                "r",
                null,
                Admin,
                DateTime.UtcNow
            )
            .Value;
        var overrides = new FakeEntitlementOverrideRepo(granted);

        var result = await RemoveTenantEntitlementOverrideHandler.Handle(
            new RemoveTenantEntitlementOverrideCommand(
                Tenant,
                "module.signature",
                "Fin",
                Admin,
                CanGrantFeatures: false
            ),
            overrides,
            new FakeUnitOfWork(),
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            NullLogger<TenantEntitlementOverride>.Instance,
            CancellationToken.None
        );

        Assert.Equal("EntitlementOverride.FeatureGrantNotPermitted", result.Error.Code);
        Assert.Single(overrides.Items);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Controller_passes_the_permission_of_the_caller(bool allowed)
    {
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<SetTenantEntitlementOverrideCommand>(c => c.CanGrantFeatures == allowed)
            .RespondWith(Result.Failure<TenantEntitlementOverrideView>(new Error("Marker.Reached", "x")));

        var response = await Controller(bus, allowed)
            .Set(Tenant, "module.email", new("true", "r", null), CancellationToken.None);

        Assert.Equal("Marker.Reached", Assert.IsType<Error>(Assert.IsType<ObjectResult>(response).Value).Code);
    }

    [Fact]
    public async Task Controller_answers_403_when_the_feature_grant_is_missing()
    {
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<SetTenantEntitlementOverrideCommand>()
            .RespondWith(
                Result.Failure<TenantEntitlementOverrideView>(
                    new Error("EntitlementOverride.FeatureGrantNotPermitted", "x")
                )
            );

        var response = await Controller(bus, allowed: false)
            .Set(Tenant, "module.email", new("true", "r", null), CancellationToken.None);

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(response).StatusCode);
    }

    private static AdminEntitlementOverridesController Controller(IMessageBus bus, bool allowed)
    {
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity(
                [
                    new Claim("sub", Admin.ToString()),
                    new Claim(ClaimNames.TenantId, Guid.NewGuid().ToString()),
                    new Claim(ClaimNames.ActorType, nameof(ActorType.PlatformAdmin)),
                ],
                "test"
            )
        );
        return new AdminEntitlementOverridesController(bus, new FixedAuthorization(allowed))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } },
        };
    }

    private static Task<Result<TenantEntitlementOverrideView>> SetAsync(
        FakeEntitlementOverrideRepo overrides,
        FakeUnitOfWork unitOfWork,
        string key,
        string value,
        bool canGrantFeatures
    )
    {
        var plan = AddOnTestCatalog.PlanWith("growth", ["customers"]);
        return SetTenantEntitlementOverrideHandler.Handle(
            new SetTenantEntitlementOverrideCommand(Tenant, key, value, "Acuerdo", null, Admin, canGrantFeatures),
            new FakeSubscriptionRepo(AddOnTestCatalog.ActiveSubscription(Tenant, plan)),
            new FakeModuleRepo(AddOnTestCatalog.Modules(["customers"], ["signature", "email"])),
            overrides,
            unitOfWork,
            new FakeSubscriptionAuditLogWriter(),
            new FakeCorrelationContext(),
            new CapturingMessageBus(),
            NullLogger<TenantEntitlementOverride>.Instance,
            CancellationToken.None
        );
    }

    /// <summary>Solo concede el permiso de conceder features, y solo si la prueba lo pide.</summary>
    private sealed class FixedAuthorization(bool allowed) : IAuthorizationService
    {
        public Task<AuthorizationResult> AuthorizeAsync(
            ClaimsPrincipal user,
            object? resource,
            IEnumerable<IAuthorizationRequirement> requirements
        ) => Task.FromResult(AuthorizationResult.Failed());

        public Task<AuthorizationResult> AuthorizeAsync(ClaimsPrincipal user, object? resource, string policyName) =>
            Task.FromResult(
                allowed
                && policyName == HasPermissionAttribute.PolicyPrefix + SubscriptionPermissions.EntitlementsGrantFeature
                    ? AuthorizationResult.Success()
                    : AuthorizationResult.Failed()
            );
    }
}
