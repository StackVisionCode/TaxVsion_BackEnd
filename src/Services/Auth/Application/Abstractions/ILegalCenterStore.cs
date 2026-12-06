using TaxVision.Auth.Domain.Terms;

namespace TaxVision.Auth.Application.Abstractions;

/// <summary>Borradores del Legal Center.</summary>
public interface ITermsDraftRepository
{
    Task AddAsync(TermsDraft draft, CancellationToken ct = default);

    Task<TermsDraft?> GetByIdAsync(Guid id, CancellationToken ct = default);

    Task<IReadOnlyList<TermsDraft>> ListAsync(CancellationToken ct = default);

    void Remove(TermsDraft draft);
}

/// <summary>Lecturas del Legal Center: historial y aceptación por versión (conteos, sin identidades).</summary>
public interface ILegalCenterQueries
{
    /// <summary>Versiones publicadas, la más reciente primero.</summary>
    Task<IReadOnlyList<TermsVersion>> ListVersionsAsync(
        TermsKind? kind,
        string? locale,
        CancellationToken ct = default
    );

    /// <summary>Oficinas distintas que aceptaron cada versión.</summary>
    Task<IReadOnlyDictionary<Guid, int>> AcceptedOfficeCountsAsync(
        IReadOnlyCollection<Guid> versionIds,
        CancellationToken ct = default
    );

    /// <summary>Oficinas cliente activas (las que deben aceptar la ToS vigente).</summary>
    Task<int> ActiveCustomerOfficeCountAsync(CancellationToken ct = default);

    Task<bool> VersionExistsAsync(TermsKind kind, string locale, string version, CancellationToken ct = default);
}
