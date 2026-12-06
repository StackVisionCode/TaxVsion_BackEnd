using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Application.Terms;

/// <summary>D-11: la aceptación cubre la versión base si es esa misma o una posterior del mismo documento e idioma.</summary>
public static class TermsAcceptanceRule
{
    public static async Task<bool> CoversAsync(
        TenantTermsAcceptance? latest,
        TermsVersion baseline,
        ITermsVersionRepository versions,
        CancellationToken ct
    )
    {
        if (latest is null)
            return false;
        if (latest.TermsVersion == baseline.Version)
            return true;
        if (latest.TermsVersionId == Guid.Empty || latest.TermsVersionId == baseline.Id)
            return false;

        var accepted = await versions.GetByIdAsync(latest.TermsVersionId, ct);
        return accepted is not null
            && accepted.Kind == baseline.Kind
            && accepted.Locale == baseline.Locale
            && accepted.EffectiveFromUtc > baseline.EffectiveFromUtc;
    }
}
