using System.Security.Claims;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.ActorTypeAuthorization;

/// <summary>El operador recibe 403 aunque el filtro de actor y el permiso lo dejen pasar; la oficina sigue igual.</summary>
public sealed class DenyPlatformAdminAttributeTests
{
    [Fact]
    public void Platform_admin_is_turned_away()
    {
        var context = Context("PlatformAdmin");

        new DenyPlatformAdminAttribute().OnAuthorization(context);

        var result = Assert.IsType<ObjectResult>(context.Result);
        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        var problem = Assert.IsType<ProblemDetails>(result.Value);
        Assert.Equal("Authz.ActorTypeNotAllowed", problem.Extensions["code"]);
    }

    [Theory]
    [InlineData("TenantAdmin")]
    [InlineData("TenantEmployee")]
    public void Office_actors_pass(string actorType)
    {
        var context = Context(actorType);

        new DenyPlatformAdminAttribute().OnAuthorization(context);

        Assert.Null(context.Result);
    }

    private static AuthorizationFilterContext Context(string actorType) =>
        new(
            new ActionContext(
                new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [new Claim("actor_type", actorType), new Claim(ClaimTypes.Role, actorType)],
                            "test"
                        )
                    ),
                },
                new RouteData(),
                new ActionDescriptor()
            ),
            []
        );
}
