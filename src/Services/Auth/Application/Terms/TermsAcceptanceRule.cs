using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Application.Terms;

/// <summary>D-11: la aceptación cubre la versión base si es esa misma o una posterior del mismo documento e idioma.</summary>
public static class TermsAcceptanceRule
{
    public static Task<bool> CoversAsync(
        TenantTermsAcceptance? latest,
        TermsVersion baseline,
        ITermsVersionRepository versions,
        CancellationToken ct
    ) => CoversAsync(latest?.TermsVersion, latest?.TermsVersionId ?? Guid.Empty, baseline, versions, ct);

    /// <summary>F0-18: la misma regla para el texto que acepta cada persona.</summary>
    public static Task<bool> CoversAsync(
        UserTermsAcceptance? latest,
        TermsVersion baseline,
        ITermsVersionRepository versions,
        CancellationToken ct
    ) => CoversAsync(latest?.TermsVersion, latest?.TermsVersionId ?? Guid.Empty, baseline, versions, ct);

    private static async Task<bool> CoversAsync(
        string? acceptedVersion,
        Guid acceptedVersionId,
        TermsVersion baseline,
        ITermsVersionRepository versions,
        CancellationToken ct
    )
    {
        if (acceptedVersion is null)
            return false;
        if (acceptedVersion == baseline.Version)
            return true;
        if (acceptedVersionId == Guid.Empty || acceptedVersionId == baseline.Id)
            return false;

        var accepted = await versions.GetByIdAsync(acceptedVersionId, ct);
        return accepted is not null
            && accepted.Kind == baseline.Kind
            && accepted.Locale == baseline.Locale
            && accepted.EffectiveFromUtc > baseline.EffectiveFromUtc;
    }
}
