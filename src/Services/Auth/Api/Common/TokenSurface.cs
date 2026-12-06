using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Api.Common;

/// <summary>
/// Superficie del token actual: el claim <c>session_surface</c> si viene; si no (token anterior), cada app por su
/// claim <c>app</c> y el Account por <c>surface</c>. Así elevar o firmar el aviso no cambia de superficie.
/// </summary>
public static class TokenSurface
{
    public static SessionSurface Of(ClaimsPrincipal user) =>
        SessionSurfaceClaimValues.Parse(SessionSurfaceClaim.Of(user))
        ?? ClientApplicationResolver.AppSurfaceOf(user.FindFirst(AccessApplication.ClaimName)?.Value)
        ?? (user.GetSurface() == AccessSurface.Account ? SessionSurface.Account : SessionSurface.Workspace);
}
