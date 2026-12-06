using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Infrastructure.Persistence.Repositories;

// Sin tenant en el contexto (login, refresh): se fija el de plataforma de forma explícita.
public sealed class OperatorNoticeRepository(AuthDbContext db) : IOperatorNoticeRepository
{
    public Task<OperatorNoticeVersion?> GetAsync(Guid id, CancellationToken ct) =>
        Notices().FirstOrDefaultAsync(notice => notice.Id == id, ct);

    public Task<OperatorNoticeVersion?> GetCurrentAsync(CancellationToken ct) =>
        Notices()
            .Where(notice => notice.Status == OperatorNoticeStatus.Published)
            .OrderByDescending(notice => notice.Version)
            .FirstOrDefaultAsync(ct);

    public async Task<int> GetLatestPublishedVersionAsync(CancellationToken ct) =>
        await Notices().MaxAsync(notice => notice.Version, ct) ?? 0;

    public async Task<IReadOnlyList<OperatorNoticeVersion>> ListAsync(CancellationToken ct) =>
        await Notices()
            .AsNoTracking()
            .OrderByDescending(notice => notice.Version == null)
            .ThenByDescending(notice => notice.Version)
            .ThenByDescending(notice => notice.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task AddAsync(OperatorNoticeVersion notice, CancellationToken ct) =>
        await db.OperatorNoticeVersions.AddAsync(notice, ct);

    private IQueryable<OperatorNoticeVersion> Notices() =>
        db.OperatorNoticeVersions.IgnoreQueryFilters().Where(notice => notice.TenantId == PlatformTenant.Id);
}

public sealed class OperatorAttestationRepository(AuthDbContext db) : IOperatorAttestationRepository
{
    public Task<OperatorAttestation?> GetAsync(Guid id, CancellationToken ct) =>
        Attestations().FirstOrDefaultAsync(attestation => attestation.Id == id, ct);

    public Task<OperatorAttestation?> FindAsync(Guid userId, Guid noticeVersionId, CancellationToken ct) =>
        Attestations().FirstOrDefaultAsync(a => a.UserId == userId && a.NoticeVersionId == noticeVersionId, ct);

    public Task<bool> ExistsAsync(Guid userId, Guid noticeVersionId, CancellationToken ct) =>
        Attestations().AnyAsync(a => a.UserId == userId && a.NoticeVersionId == noticeVersionId, ct);

    public async Task<IReadOnlyList<OperatorAttestationRow>> ListOperatorsAsync(CancellationToken ct)
    {
        var operators = await db
            .Users.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(user =>
                user.TenantId == PlatformTenant.Id && user.ActorType == UserActorType.PlatformAdmin && user.IsActive
            )
            .OrderBy(user => user.Name)
            .ThenBy(user => user.LastName)
            .Select(user => new
            {
                user.Id,
                user.Name,
                user.LastName,
                user.Email,
            })
            .ToListAsync(ct);
        var ids = operators.Select(op => op.Id).ToList();
        var signatures = await Attestations().AsNoTracking().Where(a => ids.Contains(a.UserId)).ToListAsync(ct);
        return operators
            .Select(op => new OperatorAttestationRow(
                op.Id,
                op.Name,
                op.LastName,
                op.Email,
                signatures.Where(a => a.UserId == op.Id).OrderByDescending(a => a.NoticeVersion).FirstOrDefault()
            ))
            .ToList();
    }

    public async Task AddAsync(OperatorAttestation attestation, CancellationToken ct) =>
        await db.OperatorAttestations.AddAsync(attestation, ct);

    private IQueryable<OperatorAttestation> Attestations() =>
        db.OperatorAttestations.IgnoreQueryFilters().Where(a => a.TenantId == PlatformTenant.Id);
}
