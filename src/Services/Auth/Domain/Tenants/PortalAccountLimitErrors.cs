using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Tenants;

/// <summary>Inv. 08 F4: errores del cupo de clientes con acceso al portal o la app.</summary>
public static class PortalAccountLimitErrors
{
    public const string LimitReachedCode = "Plan.PortalClientLimitReached";

    /// <summary>La oficina llegó a su cupo: no se puede dar acceso a otro cliente. Lleva <c>{ limit }</c>.</summary>
    public static Error LimitReached(int limit) =>
        new Error(
            LimitReachedCode,
            "Your plan allows up to this many clients with portal or app access. Buy more or upgrade your plan."
        ).WithParams(("limit", limit));
}
