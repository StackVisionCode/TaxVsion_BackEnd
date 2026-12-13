using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.ClientForms.Application.Participants.Abstractions;
using TaxVision.Tasks.ClientForms.Domain.Participants;
using TaxVision.Tasks.Infrastructure.Persistence;

namespace TaxVision.Tasks.Infrastructure.ClientForms.Persistence.Repositories;

internal sealed class FormParticipantRepository(TasksDbContext context) : IFormParticipantRepository
{
    public Task<FormParticipant?> GetAsync(Guid tenantId, Guid participantId, CancellationToken ct = default) =>
        context
            .FormParticipants.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == participantId, ct);

    public Task<FormParticipant?> GetUnlinkedByEmailAsync(
        Guid tenantId,
        string email,
        CancellationToken ct = default
    ) =>
        context
            .FormParticipants.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(
                item =>
                    item.TenantId == tenantId && item.Email == email.Trim().ToLower() && item.LinkedCustomerId == null,
                ct
            );

    public async Task<IReadOnlyList<Guid>> ListIdsByEmailAsync(
        Guid tenantId,
        string email,
        CancellationToken ct = default
    )
    {
        var normalized = email.Trim().ToLowerInvariant();
        return await context
            .FormParticipants.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId && item.Email == normalized)
            .Select(item => item.Id)
            .ToArrayAsync(ct);
    }

    public void Add(FormParticipant participant) => context.FormParticipants.Add(participant);

    public void Untrack(FormParticipant participant) => context.Entry(participant).State = EntityState.Detached;
}

internal sealed class FormIntakeLinkRepository(TasksDbContext context) : IFormIntakeLinkRepository
{
    // UPDLOCK + HOLDLOCK ordenan a quienes crean la fila del día; el UPDATE con tope no deja pasar de maxPerDay.
    public async Task<bool> TryConsumeDailyIntakeAsync(
        Guid tenantId,
        DateTime nowUtc,
        int maxPerDay,
        CancellationToken ct = default
    )
    {
        var day = nowUtc.Date;
        var consumed = await context
            .Database.SqlQuery<int>(
                $"""
                SET NOCOUNT ON;
                IF NOT EXISTS (SELECT 1 FROM dbo.FormIntakeDailyCounters WITH (UPDLOCK, HOLDLOCK)
                               WHERE TenantId = {tenantId} AND DayUtc = {day})
                    INSERT INTO dbo.FormIntakeDailyCounters (TenantId, DayUtc, [Count]) VALUES ({tenantId}, {day}, 0);
                UPDATE dbo.FormIntakeDailyCounters SET [Count] = [Count] + 1
                WHERE TenantId = {tenantId} AND DayUtc = {day} AND [Count] < {maxPerDay};
                SELECT @@ROWCOUNT AS [Value];
                """
            )
            .ToListAsync(ct);
        return consumed.Single() == 1;
    }

    public Task<FormIntakeLink?> GetAsync(Guid tenantId, Guid linkId, CancellationToken ct = default) =>
        context
            .FormIntakeLinks.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == linkId, ct);

    public Task<FormIntakeLink?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
        context
            .FormIntakeLinks.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<FormIntakeLink>> ListAsync(Guid tenantId, CancellationToken ct = default) =>
        await context
            .FormIntakeLinks.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .AsNoTracking()
            .Where(item => item.TenantId == tenantId)
            .OrderByDescending(item => item.CreatedAtUtc)
            .ToArrayAsync(ct);

    public async Task<IReadOnlyList<FormIntakeLink>> ListNotRevokedByResponsibleAsync(
        Guid tenantId,
        Guid responsibleUserId,
        CancellationToken ct = default
    ) => await NotRevokedByResponsible(tenantId, responsibleUserId).ToArrayAsync(ct);

    public Task<int> CountNotRevokedByResponsibleAsync(
        Guid tenantId,
        Guid responsibleUserId,
        CancellationToken ct = default
    ) => NotRevokedByResponsible(tenantId, responsibleUserId).CountAsync(ct);

    private IQueryable<FormIntakeLink> NotRevokedByResponsible(Guid tenantId, Guid responsibleUserId) =>
        context
            .FormIntakeLinks.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .Where(item =>
                item.TenantId == tenantId
                && item.ResponsibleUserId == responsibleUserId
                && item.Status != FormIntakeLinkStatus.Revoked
            );

    public void Add(FormIntakeLink link) => context.FormIntakeLinks.Add(link);
}

internal sealed class FormAccessGrantRepository(TasksDbContext context) : IFormAccessGrantRepository
{
    public Task<FormAccessGrant?> GetByRequestAsync(Guid tenantId, Guid requestId, CancellationToken ct = default) =>
        context
            .FormAccessGrants.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .Where(item => item.TenantId == tenantId && item.FormRequestId == requestId)
            .OrderByDescending(item => item.IssuedAtUtc)
            .FirstOrDefaultAsync(ct);

    public Task<FormAccessGrant?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
        context
            .FormAccessGrants.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.TokenHash == tokenHash, ct);

    public void Add(FormAccessGrant grant) => context.FormAccessGrants.Add(grant);
}

internal sealed class FormAccessChallengeRepository(TasksDbContext context) : IFormAccessChallengeRepository
{
    public Task<FormAccessChallenge?> GetAsync(Guid tenantId, Guid challengeId, CancellationToken ct = default) =>
        context
            .FormAccessChallenges.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.TenantId == tenantId && item.Id == challengeId, ct);

    public Task<FormAccessChallenge?> GetLatestAsync(
        Guid tenantId,
        Guid? grantId,
        Guid? intakeLinkId,
        IReadOnlyCollection<string> emailLookupHashes,
        CancellationToken ct = default
    ) =>
        context
            .FormAccessChallenges.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .Where(item =>
                item.TenantId == tenantId
                && item.GrantId == grantId
                && item.IntakeLinkId == intakeLinkId
                && emailLookupHashes.Contains(item.EmailLookupHash)
            )
            .OrderByDescending(item => item.IssuedAtUtc)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountIssuedAsync(
        Guid tenantId,
        IReadOnlyCollection<string> emailLookupHashes,
        DateTime sinceUtc,
        CancellationToken ct = default
    ) =>
        context
            .FormAccessChallenges.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .CountAsync(
                item =>
                    item.TenantId == tenantId
                    && emailLookupHashes.Contains(item.EmailLookupHash)
                    && item.IssuedAtUtc >= sinceUtc,
                ct
            );

    public Task<int> CountTenantIssuedAsync(Guid tenantId, DateTime sinceUtc, CancellationToken ct = default) =>
        context
            .FormAccessChallenges.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .CountAsync(item => item.TenantId == tenantId && item.IssuedAtUtc >= sinceUtc, ct);

    public Task<bool> HasActiveBlockAsync(
        Guid tenantId,
        Guid? grantId,
        Guid? intakeLinkId,
        IReadOnlyCollection<string> emailLookupHashes,
        DateTime nowUtc,
        CancellationToken ct = default
    ) =>
        context
            .FormAccessChallenges.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .AnyAsync(
                item =>
                    item.TenantId == tenantId
                    && item.GrantId == grantId
                    && item.IntakeLinkId == intakeLinkId
                    && emailLookupHashes.Contains(item.EmailLookupHash)
                    && item.BlockedUntilUtc != null
                    && item.BlockedUntilUtc > nowUtc,
                ct
            );

    public void Add(FormAccessChallenge challenge) => context.FormAccessChallenges.Add(challenge);
}

internal sealed class FormAccessSessionRepository(TasksDbContext context) : IFormAccessSessionRepository
{
    public Task<FormAccessSession?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
        context
            .FormAccessSessions.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .SingleOrDefaultAsync(item => item.SessionTokenHash == tokenHash, ct);

    public async Task<IReadOnlyList<FormAccessSession>> ListNotRevokedByRequestAsync(
        Guid tenantId,
        Guid requestId,
        CancellationToken ct = default
    ) =>
        await context
            .FormAccessSessions.IgnoreQueryFilters(TaskQueryFilters.TenantOnly)
            .Where(item => item.TenantId == tenantId && item.FormRequestId == requestId && item.RevokedAtUtc == null)
            .ToArrayAsync(ct);

    public void Add(FormAccessSession session) => context.FormAccessSessions.Add(session);
}

internal sealed class IntakeLinkDefaultsRepository(TasksDbContext context) : IIntakeLinkDefaultsRepository
{
    public Task<IntakeLinkDefaults?> GetAsync(CancellationToken ct = default) =>
        context.IntakeLinkDefaults.SingleOrDefaultAsync(item => item.Id == IntakeLinkDefaults.SingletonId, ct);

    public void Add(IntakeLinkDefaults defaults) => context.IntakeLinkDefaults.Add(defaults);
}
