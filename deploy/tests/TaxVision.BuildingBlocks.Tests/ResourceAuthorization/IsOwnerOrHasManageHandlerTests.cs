using System.Diagnostics.Metrics;
using System.Security.Claims;
using BuildingBlocks.Domain;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.ResourceAuthorization;
using Microsoft.AspNetCore.Authorization;
using TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ResourceAuthorization;

/// <summary>
/// RBAC Fase 4 (RBAC_Hardening_Plan.md) — Layer 3b (resource ownership). Función pura
/// (<see cref="AuthorizationHandler{TRequirement,TResource}"/> sin infraestructura), testeada
/// invocando <see cref="IAuthorizationHandler.HandleAsync"/> directamente sobre un
/// <see cref="AuthorizationHandlerContext"/> construido a mano — sin DI, sin TestServer, mismo
/// criterio de "sin precedente de WebApplicationFactory en el repo" que ya siguen
/// Connectors.Tests/Customer.Tests para policies.
/// </summary>
[Collection(TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization.AuthorizationMetricsCollection.Name)]
public sealed class IsOwnerOrHasManageHandlerTests
{
    private sealed class TestResource : IHasOwner
    {
        public required Guid CreatedByUserId { get; init; }
    }

    private const string ManagePermission = "cloudstorage.share.manage";

    private static ClaimsPrincipal User(params Claim[] claims) => new(new ClaimsIdentity(claims, "Test"));

    private static async Task<bool> AuthorizeAsync(
        ClaimsPrincipal user,
        TestResource resource,
        string? managePermission = null,
        PlatformBypassMode? bypassMode = null,
        IUserPermissionsSource? permissionsSource = null
    )
    {
        var handler = new IsOwnerOrHasManageHandler<TestResource>(
            managePermission,
            permissionsSource ?? new JwtEmbeddedPermissionsSource(),
            new AuthorizationMetrics(),
            bypassMode
        );
        var context = new AuthorizationHandlerContext([Operations.Revoke], user, resource);
        await handler.HandleAsync(context);
        return context.HasSucceeded;
    }

    [Fact]
    public async Task Owner_can_operate_on_their_own_resource()
    {
        var ownerId = Guid.NewGuid();
        var resource = new TestResource { CreatedByUserId = ownerId };
        var user = User(new Claim("sub", ownerId.ToString()));

        Assert.True(await AuthorizeAsync(user, resource));
    }

    [Fact]
    public async Task Non_owner_without_manage_permission_cannot_operate_on_another_users_resource()
    {
        var resource = new TestResource { CreatedByUserId = Guid.NewGuid() };
        var user = User(new Claim("sub", Guid.NewGuid().ToString()));

        Assert.False(await AuthorizeAsync(user, resource));
    }

    [Fact]
    public async Task User_with_the_manage_permission_can_operate_on_another_users_resource()
    {
        var resource = new TestResource { CreatedByUserId = Guid.NewGuid() };
        var user = User(new Claim("sub", Guid.NewGuid().ToString()), new Claim("perm", ManagePermission));

        Assert.True(await AuthorizeAsync(user, resource, ManagePermission));
    }

    [Fact]
    public async Task PlatformAdmin_can_always_operate_regardless_of_ownership()
    {
        var resource = new TestResource { CreatedByUserId = Guid.NewGuid() };
        var user = User(new Claim("sub", Guid.NewGuid().ToString()), new Claim("actor_type", "PlatformAdmin"));

        Assert.True(await AuthorizeAsync(user, resource));
    }

    /// <summary>RBAC Fase 10 — authz_decision_metric_incremented_on_deny.</summary>
    [Fact]
    public async Task Denying_ownership_increments_the_authz_decision_metric_with_layer_3b()
    {
        var measurements = new List<(long Value, string? Result, string? Layer)>();
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == AuthorizationMetrics.MeterName && instrument.Name == "authz.decision")
                    l.EnableMeasurementEvents(instrument);
            },
        };
        listener.SetMeasurementEventCallback<int>(
            (instrument, measurement, tags, state) =>
            {
                string? result = null;
                string? layer = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "result")
                        result = tag.Value?.ToString();
                    else if (tag.Key == "layer")
                        layer = tag.Value?.ToString();
                }
                measurements.Add((measurement, result, layer));
            }
        );
        listener.Start();

        var resource = new TestResource { CreatedByUserId = Guid.NewGuid() };
        var user = User(new Claim("sub", Guid.NewGuid().ToString()));

        Assert.False(await AuthorizeAsync(user, resource));

        var measurement = Assert.Single(measurements);
        Assert.Equal("deny", measurement.Result);
        Assert.Equal("3b", measurement.Layer);
    }

    // V2-F1-L14: el operador se evalúa como cualquier usuario según el modo (B5).
    [Fact]
    public async Task Legacy_lets_operator_pass()
    {
        Assert.True(
            await AuthorizeAsync(
                Operator(),
                new TestResource { CreatedByUserId = Guid.NewGuid() },
                bypassMode: PlatformBypassTestKit.Mode(PlatformBypassLevel.Legacy),
                permissionsSource: new ClaimOnlySource()
            )
        );
    }

    [Fact]
    public async Task Observe_lets_operator_pass_and_records_would_deny()
    {
        var logger = new PlatformBypassTestKit.CollectingLogger<PlatformBypassMode>();

        Assert.True(
            await AuthorizeAsync(
                Operator(),
                new TestResource { CreatedByUserId = Guid.NewGuid() },
                ManagePermission,
                PlatformBypassTestKit.Mode(PlatformBypassLevel.Observe, logger),
                new ClaimOnlySource()
            )
        );
        Assert.Contains(logger.Messages, message => message.Contains("authz.platform_bypass.would_deny"));
    }

    [Fact]
    public async Task Enforce_denies_operator_without_permission()
    {
        Assert.False(
            await AuthorizeAsync(
                Operator(),
                new TestResource { CreatedByUserId = Guid.NewGuid() },
                ManagePermission,
                PlatformBypassTestKit.Mode(PlatformBypassLevel.Enforce),
                new ClaimOnlySource()
            )
        );
    }

    [Fact]
    public async Task Enforce_allows_operator_with_permission()
    {
        Assert.True(
            await AuthorizeAsync(
                Operator(new Claim("perm", ManagePermission)),
                new TestResource { CreatedByUserId = Guid.NewGuid() },
                ManagePermission,
                PlatformBypassTestKit.Mode(PlatformBypassLevel.Enforce),
                new ClaimOnlySource()
            )
        );
    }

    private static ClaimsPrincipal Operator(params Claim[] extra) =>
        User([new Claim("sub", Guid.NewGuid().ToString()), new Claim("actor_type", "PlatformAdmin"), .. extra]);

    // Solo el claim, sin el atajo de PlatformAdmin de HasPermission: así se ve la decisión del manejador.
    private sealed class ClaimOnlySource : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(user.HasClaim("perm", permission));
    }
}
