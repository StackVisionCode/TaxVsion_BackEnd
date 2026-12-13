using BuildingBlocks.Results;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Domain.Terms;

/// <summary>F0-18 (D-23): qué texto acepta cada persona. El personal acepta el suyo y el cliente el del portal.</summary>
public static class PersonalTerms
{
    /// <summary>Los textos legales solo existen en inglés.</summary>
    public const string Locale = "en-US";

    public static readonly Error NotYours = new("Terms.NotYours", "These terms do not apply to this account.");

    public static readonly Error VersionChanged = new(
        "Terms.VersionChanged",
        "These terms changed while you were reading them. Reload and review the current version."
    );

    public static readonly Error WithoutHash = new(
        "Terms.ContentHashMissing",
        "This version has no content hash, so it can't be accepted."
    );

    public static TermsKind? KindFor(UserActorType actorType) =>
        actorType switch
        {
            UserActorType.TenantAdmin or UserActorType.TenantEmployee => TermsKind.StaffTerms,
            UserActorType.CustomerPortal => TermsKind.PortalTerms,
            _ => null,
        };
}
