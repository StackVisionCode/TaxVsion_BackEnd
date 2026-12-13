using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Terms.Personal;
using TaxVision.Auth.Domain.Terms;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Aceptaciones personales en memoria.</summary>
internal sealed class InMemoryUserTermsAcceptances : IUserTermsAcceptanceRepository
{
    public List<UserTermsAcceptance> All { get; } = [];

    public UserTermsAcceptance Seed(Guid tenantId, Guid userId, UserActorType actor, TermsVersion version)
    {
        var acceptance = UserTermsAcceptance
            .Accept(
                tenantId,
                userId,
                actor,
                version,
                new UserTermsEvidence("203.0.113.9", "ua", "Chrome on Windows", Guid.NewGuid()),
                DateTime.UtcNow
            )
            .Value;
        All.Add(acceptance);
        return acceptance;
    }

    public Task AddAsync(UserTermsAcceptance acceptance, CancellationToken ct = default)
    {
        All.Add(acceptance);
        return Task.CompletedTask;
    }

    public Task<UserTermsAcceptance?> GetByVersionAsync(
        Guid tenantId,
        Guid userId,
        Guid termsVersionId,
        CancellationToken ct = default
    ) =>
        Task.FromResult(
            All.FirstOrDefault(a => a.TenantId == tenantId && a.UserId == userId && a.TermsVersionId == termsVersionId)
        );

    public Task<IReadOnlyDictionary<Guid, UserTermsAcceptance>> GetLatestAsync(
        Guid tenantId,
        IReadOnlyCollection<Guid> userIds,
        TermsKind kind,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyDictionary<Guid, UserTermsAcceptance>>(
            All.Where(a => a.TenantId == tenantId && a.Kind == kind && userIds.Contains(a.UserId))
                .GroupBy(a => a.UserId)
                .ToDictionary(g => g.Key, g => g.MaxBy(a => a.AcceptedAtUtc)!)
        );

    public Task<IReadOnlyDictionary<Guid, int>> CountByVersionAsync(
        IReadOnlyCollection<Guid> termsVersionIds,
        CancellationToken ct = default
    ) =>
        Task.FromResult<IReadOnlyDictionary<Guid, int>>(
            All.Where(a => termsVersionIds.Contains(a.TermsVersionId))
                .GroupBy(a => a.TermsVersionId)
                .ToDictionary(g => g.Key, g => g.Count())
        );
}

/// <summary>Versiones publicadas en memoria, con la regla de la versión base.</summary>
internal sealed class InMemoryTermsVersions : ITermsVersionRepository
{
    private readonly List<TermsVersion> _all = [];

    public TermsVersion Seed(TermsKind kind, string version, int daysAgo = 1, bool requiresReacceptance = true)
    {
        var published = TermsVersion
            .Publish(
                kind,
                version,
                Guid.NewGuid(),
                new string('a', 64),
                PersonalTerms.Locale,
                Guid.NewGuid(),
                DateTime.UtcNow.AddDays(-daysAgo),
                requiresReacceptance: requiresReacceptance
            )
            .Value;
        _all.Add(published);
        return published;
    }

    public Task AddAsync(TermsVersion version, CancellationToken ct = default) => throw new NotSupportedException();

    public Task<TermsVersion?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        Task.FromResult(_all.FirstOrDefault(v => v.Id == id));

    public Task<TermsVersion?> GetByContentFileIdAsync(Guid contentFileId, CancellationToken ct = default) =>
        throw new NotSupportedException();

    public Task<TermsVersion?> GetCurrentAsync(
        TermsKind kind,
        string locale,
        DateTime nowUtc,
        CancellationToken ct = default
    ) => Task.FromResult(Latest(v => v.Kind == kind && v.Locale == locale));

    public Task<TermsVersion?> GetAcceptanceBaselineAsync(
        TermsKind kind,
        string locale,
        DateTime nowUtc,
        CancellationToken ct = default
    ) => Task.FromResult(Latest(v => v.Kind == kind && v.Locale == locale && v.RequiresReacceptance));

    public PersonalTermsReader Reader(IUserTermsAcceptanceRepository acceptances) => new(acceptances, this);

    private TermsVersion? Latest(Func<TermsVersion, bool> match) =>
        _all.Where(match).OrderByDescending(v => v.EffectiveFromUtc).FirstOrDefault();
}
