using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Controllers;
using TaxVision.Subscription.Application.Usage.Queries;
using Wolverine;
using Xunit;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>
/// Consumo por sesión de oficina: sin permiso propio (cualquier empleado ve estado, límite y consumo); el detalle
/// comercial solo con <c>billing.view</c>; la oficina sale siempre del token, nunca de la petición.
/// </summary>
public sealed class MyUsageEndpointTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    [Fact]
    public void Endpoint_is_a_session_read_without_its_own_permission()
    {
        var action = typeof(SubscriptionsController).GetMethod(nameof(SubscriptionsController.GetMyUsage))!;

        Assert.Equal("me/usage", action.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Empty(action.GetCustomAttributes<HasPermissionAttribute>());
        Assert.DoesNotContain(action.GetParameters(), p => p.ParameterType == typeof(Guid));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Commercial_detail_follows_billing_view(bool canViewBilling)
    {
        IReadOnlyList<MyUsageItemResponse> marker = [];
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<GetMyUsageQuery>(q =>
                q.TenantId == Tenant && q.IncludeCommercialDetail == canViewBilling
            )
            .RespondWith(Result.Success(marker));
        var controller = Controller(bus);

        var response = await controller.GetMyUsage(new StubPermissions(canViewBilling), CancellationToken.None);

        Assert.Same(marker, Assert.IsType<OkObjectResult>(response).Value);
    }

    [Fact]
    public async Task Without_an_office_in_the_token_it_is_unauthorized()
    {
        var controller = new SubscriptionsController(new TestMessageContext())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) },
            },
        };

        var response = await controller.GetMyUsage(new StubPermissions(true), CancellationToken.None);

        Assert.IsType<UnauthorizedResult>(response);
    }

    private static SubscriptionsController Controller(IMessageBus bus) =>
        new(bus)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim(ClaimNames.ActorType, ActorType.TenantEmployee.ToString()),
                                new Claim(ClaimNames.TenantId, Tenant.ToString()),
                                new Claim("sub", Guid.NewGuid().ToString()),
                            ],
                            "test"
                        )
                    ),
                },
            },
        };

    private sealed class StubPermissions(bool allowed) : IUserPermissionsSource
    {
        public Task<bool> HasPermissionAsync(ClaimsPrincipal user, string permission, CancellationToken ct = default) =>
            Task.FromResult(allowed && permission == SubscriptionPermissions.BillingView);
    }
}
