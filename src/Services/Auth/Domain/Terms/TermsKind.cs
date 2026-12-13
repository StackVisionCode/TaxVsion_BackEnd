namespace TaxVision.Auth.Domain.Terms;

public enum TermsKind
{
    TermsOfService,
    PrivacyPolicy,

    /// <summary>F0-18: lo acepta cada persona del equipo de la oficina.</summary>
    StaffTerms,

    /// <summary>F0-18: lo acepta cada cliente del portal.</summary>
    PortalTerms,
}
