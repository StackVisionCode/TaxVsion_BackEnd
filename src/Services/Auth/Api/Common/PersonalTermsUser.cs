using System.Security.Claims;
using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Auth.Domain.RefreshTokens;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Api.Common;

/// <summary>
/// F0-18: persona del token a la que se le pide su propio texto. Las apps móviles y el Account del Landing no tienen
/// esa pantalla: quedan exentos por la superficie firmada en el token, nunca por un dato de la petición. Tampoco se le
/// pide a quien solo entra a descargar lo de una oficina cerrada.
/// </summary>
public sealed record PersonalTermsUser(Guid TenantId, Guid UserId, UserActorType ActorType)
{
    public static bool TryRead(ClaimsPrincipal user, out PersonalTermsUser person)
    {
        person = default!;
        var surface = TokenSurface.Of(user);
        if (
            surface.IsApp()
            || surface == SessionSurface.Account
            || ClosedTenantExportAccess.IsExportOnly(user)
            || ClosedOfficePortalAccess.HasMark(user)
            || !user.TryGetTenantId(out var tenantId)
            || !user.TryGetUserId(out var userId)
            || !Enum.TryParse<UserActorType>(user.GetActorType()?.ToString(), out var actorType)
            || PersonalTerms.KindFor(actorType) is null
        )
            return false;

        person = new PersonalTermsUser(tenantId, userId, actorType);
        return true;
    }
}
