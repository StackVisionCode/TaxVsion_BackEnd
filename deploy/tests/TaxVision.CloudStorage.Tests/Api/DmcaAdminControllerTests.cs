using System.Net;
using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using BuildingBlocks.Web.Common;
using BuildingBlocks.Web.Security;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Api.Controllers;
using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Tests.Application;
using TaxVision.CloudStorage.Tests.TestDoubles;

namespace TaxVision.CloudStorage.Tests.Api;

/// <summary>
/// DMCA de plataforma: permiso propio de plataforma, reautenticación de 10 minutos, motivo, Idempotency-Key,
/// listado de solo metadatos y el duplicado responde 409.
/// </summary>
public sealed class DmcaAdminControllerTests
{
    private const string ReadPermission = "platform.legal.dmca.read";
    private const string ManagePermission = "platform.legal.dmca.manage";

    private readonly FakeMessageBus _bus = new();

    [Theory]
    [InlineData(nameof(DmcaAdminController.RegisterTakedown))]
    [InlineData(nameof(DmcaAdminController.Reinstate))]
    public void Writes_require_platform_permission_reauth_and_idempotency(string action)
    {
        var method = typeof(DmcaAdminController).GetMethod(action)!;

        Assert.Equal([ManagePermission], Permissions(method));
        Assert.Equal(10, method.GetCustomAttribute<RequireRecentAuthenticationAttribute>()?.Minutes);
        Assert.Contains(method.GetCustomAttributes(), a => a.GetType().Name == "AdminIdempotentAttribute");
    }

    [Fact]
    public void List_requires_platform_read_permission()
    {
        var method = typeof(DmcaAdminController).GetMethod("List");

        Assert.NotNull(method);
        Assert.Equal([ReadPermission], Permissions(method));
        Assert.Null(method.GetCustomAttribute<RequireRecentAuthenticationAttribute>());
        Assert.Equal(
            [ActorType.PlatformAdmin],
            typeof(DmcaAdminController).GetCustomAttribute<AllowActorTypesAttribute>()!.ActorTypes
        );
    }

    [Fact]
    public async Task Duplicate_active_notice_returns_409()
    {
        _bus.OnInvokeWithResult = _ =>
            Task.FromResult<object?>(Result.Failure<Guid>(DmcaErrors.ActiveNoticeAlreadyExists));

        var result = await Controller()
            .RegisterTakedown(
                Guid.NewGuid(),
                new DmcaAdminController.RegisterDmcaTakedownRequest(
                    Guid.NewGuid(),
                    "Acme Rights Holder",
                    "legal@acme.example",
                    "A photograph",
                    "The same photograph",
                    true,
                    "Valid notice received by the legal team"
                ),
                CancellationToken.None
            );

        var objectResult = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, objectResult.StatusCode);
        Assert.Equal(DmcaErrors.ActiveNoticeAlreadyExists.Code, Assert.IsType<Error>(objectResult.Value).Code);
    }

    [Fact]
    public async Task Reinstate_sends_reason_and_operator_stamp()
    {
        object? sent = null;
        _bus.OnInvokeWithResult = message =>
        {
            sent = message;
            return Task.FromResult<object?>(Result.Success());
        };

        var result = await Controller()
            .Reinstate(
                Guid.NewGuid(),
                Guid.NewGuid(),
                new DmcaAdminController.ReinstateRequest("Counter-notice accepted after the wait", null),
                CancellationToken.None
            );

        Assert.IsType<NoContentResult>(result);
        var command = Assert.IsType<ReinstateDmcaFileCommand>(sent);
        Assert.Equal("Counter-notice accepted after the wait", command.Reason);
        Assert.Equal(OperatorStamps.OperatorId, command.Operator?.OperatorUserId);
    }

    private static string[] Permissions(MethodInfo method) =>
        method
            .GetCustomAttributes<HasPermissionAttribute>()
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private DmcaAdminController Controller()
    {
        var correlation = new CorrelationContext();
        correlation.Set("trace-dmca");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(
                new ClaimsIdentity(
                    [
                        new Claim("sub", OperatorStamps.OperatorId.ToString()),
                        new Claim(ClaimNames.ActorType, nameof(ActorType.PlatformAdmin)),
                    ],
                    "test"
                )
            ),
            RequestServices = new ServiceCollection()
                .AddSingleton<ICorrelationContext>(correlation)
                .AddSingleton(Options.Create(new PlatformAuditOptions { Enabled = true }))
                .BuildServiceProvider(),
        };
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.7");
        return new DmcaAdminController(_bus, correlation)
        {
            ControllerContext = new ControllerContext { HttpContext = context },
        };
    }
}
