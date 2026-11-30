using System.Reflection;
using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using BuildingBlocks.Results;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Subscription.Api.Controllers;
using TaxVision.Subscription.Application.Entitlements.Queries;
using Wolverine;
using Xunit;

namespace TaxVision.Subscription.Tests.Api;

/// <summary>Catálogo de claves por sesión: campos públicos para todos; los técnicos solo para PlatformAdmin.</summary>
public sealed class EntitlementCatalogEndpointTests
{
    [Fact]
    public void Endpoint_is_a_session_read_without_its_own_permission()
    {
        var action = typeof(EntitlementsController).GetMethod(nameof(EntitlementsController.GetCatalog))!;

        Assert.Equal("catalog", action.GetCustomAttribute<HttpGetAttribute>()!.Template);
        Assert.Empty(action.GetCustomAttributes<HasPermissionAttribute>());
    }

    [Theory]
    [InlineData(ActorType.TenantEmployee, false)]
    [InlineData(ActorType.TenantAdmin, false)]
    [InlineData(ActorType.PlatformAdmin, true)]
    public async Task Only_a_platform_admin_asks_for_the_technical_fields(ActorType actor, bool technical)
    {
        IReadOnlyList<EntitlementCatalogEntryResponse> marker = [];
        var bus = new TestMessageContext();
        bus.WhenInvokedMessageOf<GetEntitlementCatalogQuery>(q => q.IncludeTechnical == technical)
            .RespondWith(Result.Success(marker));
        var principal = new ClaimsPrincipal(
            new ClaimsIdentity([new Claim(ClaimNames.ActorType, actor.ToString())], "test")
        );
        var controller = new EntitlementsController(bus)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = principal } },
        };

        var response = await controller.GetCatalog(CancellationToken.None);

        Assert.Same(marker, Assert.IsType<OkObjectResult>(response).Value);
    }

    [Fact]
    public void Office_users_see_the_public_fields_only()
    {
        var entries = GetEntitlementCatalogHandler
            .Handle(new GetEntitlementCatalogQuery(IncludeTechnical: false))
            .Value;

        // Una entrada por clave del registro (crece con cada clave nueva).
        Assert.Equal(BuildingBlocks.Entitlements.EntitlementKeyRegistry.All.Count, entries.Count);
        var seats = entries.Single(e => e.Key == "seats.max");
        Assert.Equal("Capacity", seats.Kind);
        Assert.Equal("Int", seats.ValueType);
        Assert.Equal("seat", seats.Unit);
        Assert.Equal("None", seats.Period);
        Assert.False(seats.AllowsUnlimited);
        Assert.Equal("Staff seats", seats.Labels.En.Name);
        Assert.Equal("Asientos del equipo", seats.Labels.Es.Name);
        Assert.All(
            entries,
            e =>
            {
                Assert.Null(e.TechnicalMin);
                Assert.Null(e.TechnicalMax);
                Assert.Null(e.AddOnRule);
                Assert.Null(e.OverrideRule);
                Assert.Null(e.OwnerContext);
                Assert.Null(e.FailureMode);
                Assert.Null(e.Billable);
            }
        );
    }

    [Fact]
    public void Platform_admin_also_sees_the_technical_fields()
    {
        var entries = GetEntitlementCatalogHandler.Handle(new GetEntitlementCatalogQuery(IncludeTechnical: true)).Value;

        var meeting = entries.Single(e => e.Key == "communication.max_meeting_minutes");
        Assert.Equal(5, meeting.TechnicalMin);
        Assert.Equal(480, meeting.TechnicalMax);
        Assert.Equal("NotSold", meeting.AddOnRule);
        Assert.Equal("Replace", meeting.OverrideRule);
        Assert.Equal("Communication", meeting.OwnerContext);
        Assert.Equal("Closed", meeting.FailureMode);
        Assert.True(meeting.Billable);
    }
}
