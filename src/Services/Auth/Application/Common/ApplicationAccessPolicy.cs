using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Common;

/// <summary>
/// Política pura del acceso comercial por aplicación (molde de <see cref="BillingAccessPolicy"/>). Se evalúa siempre
/// después de la facturación, que gana (APP-011).
/// </summary>
public static class ApplicationAccessPolicy
{
    public static ApplicationAccessDecision Evaluate(
        ClientApplication application,
        TenantApplicationAccess access,
        DateTime nowUtc
    )
    {
        var status = access.Resolve(application, nowUtc);
        return status.State switch
        {
            ApplicationAccessState.Allowed => ApplicationAccessDecision.Unchecked(application),
            ApplicationAccessState.Grace => new(
                application,
                ApplicationAccessVerdict.Grace,
                status.GraceEndsAtUtc,
                null
            ),
            _ => NotIncluded(application, access, nowUtc),
        };
    }

    // Sin derecho: ofrece la otra aplicación del cliente si sigue disponible; el portal con app es solo identidad.
    private static ApplicationAccessDecision NotIncluded(
        ClientApplication application,
        TenantApplicationAccess access,
        DateTime nowUtc
    )
    {
        var other = AlternativeOf(application);
        ClientApplication? alternative =
            other is { } candidate && access.Resolve(candidate, nowUtc).State != ApplicationAccessState.NotIncluded
                ? candidate
                : null;
        var verdict =
            application == ClientApplication.ClientPortal && alternative == ClientApplication.ClientMobile
                ? ApplicationAccessVerdict.IdentityOnly
                : ApplicationAccessVerdict.NotIncluded;
        return new(application, verdict, null, alternative);
    }

    private static ClientApplication? AlternativeOf(ClientApplication application) =>
        application switch
        {
            ClientApplication.ClientPortal => ClientApplication.ClientMobile,
            ClientApplication.ClientMobile => ClientApplication.ClientPortal,
            _ => null,
        };
}
