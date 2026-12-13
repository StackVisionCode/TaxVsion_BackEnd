using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>F0-18: pruebas de aceptación personal. Solo agrega y lee.</summary>
public interface IUserTermsAcceptanceRepository
{
    Task AddAsync(UserTermsAcceptance acceptance, CancellationToken ct = default);

    Task<UserTermsAcceptance?> GetByVersionAsync(
        Guid tenantId,
        Guid userId,
        Guid termsVersionId,
        CancellationToken ct = default
    );

    /// <summary>La última aceptación de cada persona para ese texto; quien no aceptó no aparece.</summary>
    Task<IReadOnlyDictionary<Guid, UserTermsAcceptance>> GetLatestAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> userIds,
        TermsKind kind,
        CancellationToken ct = default
    );

    /// <summary>Personas que aceptaron cada versión (solo conteos).</summary>
    Task<IReadOnlyDictionary<Guid, int>> CountByVersionAsync(
        IReadOnlyCollection<Guid> termsVersionIds,
        CancellationToken ct = default
    );
}
