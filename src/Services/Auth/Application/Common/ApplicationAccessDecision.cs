using TaxVision.Auth.Domain.Tenants;

namespace TaxVision.Auth.Application.Common;

/// <summary>Qué decidió la política para una aplicación, la gracia y la otra aplicación del cliente si está disponible.</summary>
public sealed record ApplicationAccessDecision(
    ClientApplication Application,
    ApplicationAccessVerdict Verdict,
    DateTime? GraceEndsAtUtc,
    ClientApplication? Alternative
)
{
    /// <summary>Aplicación con derecho, o sin derecho comercial propio (CRM web, consola, Account): pasa.</summary>
    public static ApplicationAccessDecision Unchecked(ClientApplication application) =>
        new(application, ApplicationAccessVerdict.Allowed, null, null);
}
