using BuildingBlocks.ActorTypeAuthorization;
using TaxVision.Auth.Domain.RefreshTokens;

namespace TaxVision.Auth.Application.Common;

/// <summary>Traducción entre <see cref="SessionSurface"/> y el claim <see cref="SessionSurfaceClaim.Type"/>.</summary>
public static class SessionSurfaceClaimValues
{
    public static string Of(SessionSurface surface) =>
        surface switch
        {
            SessionSurface.Workspace => SessionSurfaceClaim.Workspace,
            SessionSurface.Account => SessionSurfaceClaim.Account,
            SessionSurface.Mobile => SessionSurfaceClaim.Mobile,
            SessionSurface.SupportMobile => SessionSurfaceClaim.SupportMobile,
            SessionSurface.CrmMobile => SessionSurfaceClaim.CrmMobile,
            SessionSurface.PlatformConsole => SessionSurfaceClaim.PlatformConsole,
            _ => throw new ArgumentOutOfRangeException(nameof(surface), surface, "Unknown session surface."),
        };

    /// <summary>La superficie del claim, o null si falta o no se reconoce.</summary>
    public static SessionSurface? Parse(string? value) =>
        value switch
        {
            SessionSurfaceClaim.Workspace => SessionSurface.Workspace,
            SessionSurfaceClaim.Account => SessionSurface.Account,
            SessionSurfaceClaim.Mobile => SessionSurface.Mobile,
            SessionSurfaceClaim.SupportMobile => SessionSurface.SupportMobile,
            SessionSurfaceClaim.CrmMobile => SessionSurface.CrmMobile,
            SessionSurfaceClaim.PlatformConsole => SessionSurface.PlatformConsole,
            _ => null,
        };
}
