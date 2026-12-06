using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Regla fija del aviso del operador, para las pruebas que no tratan de él.</summary>
internal sealed class FixedOperatorAttestation(bool mustSign = false) : IOperatorAttestationRequirement
{
    public bool MustSign { get; set; } = mustSign;

    public Task<bool> MustSignAsync(User user, CancellationToken ct) => Task.FromResult(MustSign);
}

internal sealed class InMemoryOperatorNoticeRepository : IOperatorNoticeRepository
{
    public List<OperatorNoticeVersion> Notices { get; } = [];

    public Task<OperatorNoticeVersion?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Notices.FirstOrDefault(notice => notice.Id == id));

    public Task<OperatorNoticeVersion?> GetCurrentAsync(CancellationToken ct) =>
        Task.FromResult(
            Notices
                .Where(notice => notice.Status == OperatorNoticeStatus.Published)
                .OrderByDescending(notice => notice.Version)
                .FirstOrDefault()
        );

    public Task<int> GetLatestPublishedVersionAsync(CancellationToken ct) =>
        Task.FromResult(
            Notices.Where(notice => notice.Version is not null).Select(n => n.Version!.Value).DefaultIfEmpty(0).Max()
        );

    public Task<IReadOnlyList<OperatorNoticeVersion>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OperatorNoticeVersion>>(Notices.ToList());

    public Task AddAsync(OperatorNoticeVersion notice, CancellationToken ct)
    {
        Notices.Add(notice);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryOperatorAttestationRepository : IOperatorAttestationRepository
{
    public List<OperatorAttestation> Attestations { get; } = [];
    public List<(Guid UserId, string Name, string LastName, string Email)> Operators { get; } = [];

    public Task<OperatorAttestation?> GetAsync(Guid id, CancellationToken ct) =>
        Task.FromResult(Attestations.FirstOrDefault(attestation => attestation.Id == id));

    public Task<OperatorAttestation?> FindAsync(Guid userId, Guid noticeVersionId, CancellationToken ct) =>
        Task.FromResult(Attestations.FirstOrDefault(a => a.UserId == userId && a.NoticeVersionId == noticeVersionId));

    public Task<bool> ExistsAsync(Guid userId, Guid noticeVersionId, CancellationToken ct) =>
        Task.FromResult(Attestations.Any(a => a.UserId == userId && a.NoticeVersionId == noticeVersionId));

    public Task<IReadOnlyList<OperatorAttestationRow>> ListOperatorsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OperatorAttestationRow>>(
            Operators
                .Select(op => new OperatorAttestationRow(
                    op.UserId,
                    op.Name,
                    op.LastName,
                    op.Email,
                    Attestations
                        .Where(a => a.UserId == op.UserId)
                        .OrderByDescending(a => a.NoticeVersion)
                        .FirstOrDefault()
                ))
                .ToList()
        );

    public Task AddAsync(OperatorAttestation attestation, CancellationToken ct)
    {
        Attestations.Add(attestation);
        return Task.CompletedTask;
    }
}

/// <summary>Operadores activos fijos (los demás métodos no se usan en estas pruebas).</summary>
internal sealed class FixedActiveOperators(params Guid[] ids) : IBreakGlassAccounts
{
    public Task<IReadOnlyList<Guid>> GetActiveOperatorIdsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Guid>>(ids);

    public Task<IReadOnlyList<Guid>> GetExpiredActiveAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        throw new NotSupportedException();

    public Task<IReadOnlyList<Guid>> GetReviewOverdueAsync(DateTime nowUtc, int take, CancellationToken ct) =>
        throw new NotSupportedException();
}
