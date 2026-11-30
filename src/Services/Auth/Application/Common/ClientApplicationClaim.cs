using BuildingBlocks.ActorTypeAuthorization;

namespace TaxVision.Auth.Application.Common;

/// <summary>Claim <c>app</c> del access token: la aplicación derivada por el servidor (03 §4.3).</summary>
public static class ClientApplicationClaim
{
    public const string Type = AccessApplication.ClaimName;
}
