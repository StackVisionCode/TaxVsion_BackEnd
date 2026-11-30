using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Common;

/// <summary>Errores de negocio del acceso por aplicación (APP-019). Sin plan, precio ni estado de pago.</summary>
public static class ApplicationAccessErrors
{
    public const string NotIncludedCode = "Auth.ApplicationAccessNotIncluded";
    public const string NotIncludedReason = "application_not_included";

    /// <summary>Motivo de revocación de una sesión cortada por perder la aplicación (lista cerrada de Auth).</summary>
    public const string AccessRemovedReason = "application_access_removed";

    public static Error NotIncluded(ApplicationAccessDecision decision)
    {
        var error = new Error(NotIncludedCode, "This application isn't available for your tax office right now.")
        {
            Reason = NotIncludedReason,
        };
        var application = ClientApplicationCodes.Code(decision.Application);
        return decision.Alternative is { } alternative
            ? error.WithParams(
                ("application", application),
                ("alternativeApplication", ClientApplicationCodes.Code(alternative))
            )
            : error.WithParams(("application", application));
    }

    /// <summary>Invitar sin portal ni app: la cuenta no podría entrar a ningún lado (APP-018).</summary>
    public static readonly Error ClientApplicationsNotIncluded = new Error(
        "Auth.ClientApplicationsNotIncluded",
        "Your tax office doesn't include the client portal or the client app."
    ).WithParams(
        (
            "applications",
            new[]
            {
                ClientApplicationCodes.Code(ClientApplication.ClientPortal),
                ClientApplicationCodes.Code(ClientApplication.ClientMobile),
            }
        )
    );
}
