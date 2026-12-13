using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using TaxVision.Growth.Api.Controllers;

namespace TaxVision.Growth.Tests.Api;

// D-60: la atribución nace en el alta; no hay endpoint para atribuir a mano. D-59: solo el dueño regenera el código.
public sealed class ReferralsControllerAttributionTests
{
    [Fact]
    public void There_is_no_endpoint_to_create_an_attribution_by_hand()
    {
        Assert.Null(typeof(ReferralsController).GetMethod("CreateAttribution"));
    }

    [Fact]
    public async Task Only_the_owner_regenerates_the_referral_code()
    {
        var controller = new ReferralsController(null!, null!)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(
                        new ClaimsIdentity(
                            [
                                new Claim("sub", Guid.NewGuid().ToString()),
                                new Claim(ClaimNames.TenantId, Guid.NewGuid().ToString()),
                                new Claim(ClaimNames.IsOwner, "false"),
                            ],
                            "test"
                        )
                    ),
                },
            },
        };

        var response = await controller.RegenerateCode("regen-1", CancellationToken.None);

        var status = Assert.IsAssignableFrom<ObjectResult>(response);
        Assert.Equal(StatusCodes.Status403Forbidden, status.StatusCode);
    }
}
