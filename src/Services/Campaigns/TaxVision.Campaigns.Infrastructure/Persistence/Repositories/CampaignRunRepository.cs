using System.Linq.Expressions;
using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Campaigns.Application.RateLimiting;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Infrastructure.Persistence.Repositories;

public sealed class CampaignRunRepository(CampaignsDbContext db) : ICampaignRunRepository
{
    // IgnoreQueryFilters(): tenantId ya viene explícito y validado desde Application; el filtro
    // ambiental global no está garantizado poblado en el scope de DI de un handler de Wolverine.
    public Task<CampaignRun?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct = default) =>
        db
            .CampaignRuns.IgnoreQueryFilters()
            .Include(r => r.Recipients)
            .FirstOrDefaultAsync(r => r.Id == id && r.TenantId == tenantId, ct);

    public Task<CampaignRun?> GetForResultAsync(
        Guid tenantId,
        Guid runId,
        string dispatchId,
        CancellationToken ct = default
    ) => LoadForResultAsync(tenantId, runId, x => x.DispatchId == dispatchId, ct);

    public async Task<CampaignRun?> GetForDispatchResultAsync(
        Guid tenantId,
        string dispatchId,
        CancellationToken ct = default
    )
    {
        var runId = await db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.DispatchId == dispatchId)
            .Select(r => (Guid?)r.RunId)
            .FirstOrDefaultAsync(ct);
        return runId is { } id ? await LoadForResultAsync(tenantId, id, x => x.DispatchId == dispatchId, ct) : null;
    }

    public async Task<CampaignRun?> GetForRecipientResultAsync(
        Guid tenantId,
        Guid recipientId,
        CancellationToken ct = default
    )
    {
        var runId = await db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.Id == recipientId)
            .Select(r => (Guid?)r.RunId)
            .FirstOrDefaultAsync(ct);
        return runId is { } id ? await LoadForResultAsync(tenantId, id, x => x.Id == recipientId, ct) : null;
    }

    // CMP-04: UPDLOCK pone en fila los resultados de un run hasta el commit, también entre réplicas. Sin él, en una
    // ráfaga casi todos pierden la RowVersion y los reintentos se agotan. La RowVersion sigue contra los demás escritores.
    private Task<CampaignRun?> LoadForResultAsync(
        Guid tenantId,
        Guid runId,
        Expression<Func<CampaignRecipient, bool>> unit,
        CancellationToken ct
    ) =>
        db
            .CampaignRuns.FromSqlInterpolated(
                $"SELECT * FROM CampaignRuns WITH (UPDLOCK, ROWLOCK) WHERE Id = {runId} AND TenantId = {tenantId}"
            )
            .IgnoreQueryFilters()
            .Include(r => r.Recipients.AsQueryable().Where(unit))
            .FirstOrDefaultAsync(ct);

    public async Task<PagedResult<CampaignRun>> ListByCampaignAsync(
        Guid tenantId,
        Guid campaignId,
        int page,
        int size,
        CancellationToken ct = default
    )
    {
        var query = db
            .CampaignRuns.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CampaignId == campaignId)
            .OrderByDescending(r => r.CreatedAtUtc);

        var totalCount = await query.CountAsync(ct);
        var items = await query.Skip((page - 1) * size).Take(size).Include(r => r.Recipients).ToListAsync(ct);
        return new PagedResult<CampaignRun>(items, page, size, totalCount);
    }

    // Proyección delgada sin Include(Recipients): seek en IX_CampaignRuns_TenantId_CreatedAtUtc.
    public async Task<RecentCampaignRunsResponse> ListRecentAsync(
        Guid tenantId,
        int take,
        DateTime nowUtc,
        CancellationToken ct = default
    )
    {
        var rows = await db
            .CampaignRuns.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.TenantId == tenantId)
            .OrderByDescending(r => r.CreatedAtUtc)
            .ThenByDescending(r => r.Id)
            .Take(take)
            .Select(r => new
            {
                r.Id,
                r.CampaignId,
                Campaign = db
                    .Campaigns.IgnoreQueryFilters()
                    .Where(c => c.TenantId == tenantId && c.Id == r.CampaignId)
                    .Select(c => new { c.Name, c.Status })
                    .FirstOrDefault(),
                r.Status,
                r.TriggerKind,
                r.RecipientCount,
                r.CounterDispatched,
                r.CounterAccepted,
                r.CounterDelivered,
                r.CounterFailed,
                r.CounterSkipped,
                r.CounterUnknown,
                r.CreatedAtUtc,
                r.FinishedAtUtc,
            })
            .ToListAsync(ct);

        // Agendados Active desde ahora: IX_CampaignSchedules_TenantId_Status_NextFireAtUtc.
        var active = db
            .CampaignSchedules.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.TenantId == tenantId && s.Status == ScheduleStatus.Active && s.NextFireAtUtc >= nowUtc);
        var nextFire = await active.MinAsync(s => s.NextFireAtUtc, ct);
        var campaignIds = rows.Select(r => r.CampaignId).Distinct().ToList();
        var nextByCampaign =
            campaignIds.Count == 0
                ? new Dictionary<Guid, DateTime?>()
                : await active
                    .Where(s => campaignIds.Contains(s.CampaignId))
                    .GroupBy(s => s.CampaignId)
                    .Select(g => new { CampaignId = g.Key, Next = g.Min(s => s.NextFireAtUtc) })
                    .ToDictionaryAsync(x => x.CampaignId, x => x.Next, ct);

        var items = rows.Select(r => new RecentCampaignRunItem(
                r.Id,
                r.CampaignId,
                r.Campaign?.Name,
                r.Campaign?.Status.ToString(),
                r.Status.ToString(),
                r.TriggerKind,
                r.RecipientCount,
                r.CounterDispatched,
                r.CounterAccepted,
                r.CounterDelivered,
                r.CounterFailed,
                r.CounterSkipped,
                r.CounterUnknown,
                r.CreatedAtUtc,
                r.FinishedAtUtc,
                nextByCampaign.GetValueOrDefault(r.CampaignId)
            ))
            .ToList();
        return new RecentCampaignRunsResponse(items, nextFire);
    }

    public async Task AddAsync(CampaignRun run, CancellationToken ct = default) =>
        await db.CampaignRuns.AddAsync(run, ct);

    public async Task<IReadOnlyList<StaleRunRef>> ListStaleDispatchingAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .CampaignRuns.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.Status == CampaignRunStatus.Dispatching && r.CreatedAtUtc < createdBeforeUtc)
            .OrderBy(r => r.CreatedAtUtc)
            .Take(batchSize)
            .Select(r => new StaleRunRef(r.TenantId, r.Id))
            .ToListAsync(ct);

    public async Task<IReadOnlyList<StaleRunRef>> ListCreatedBeforeAsync(
        DateTime createdBeforeUtc,
        int batchSize,
        CancellationToken ct = default
    ) =>
        await db
            .CampaignRuns.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.Status == CampaignRunStatus.Created && r.CreatedAtUtc < createdBeforeUtc)
            // Oficina sin el módulo: no se reserva ni despacha, así que no ocupa el lote.
            .Where(r =>
                !db
                    .TenantPlanCodeProjections.IgnoreQueryFilters()
                    .Any(p => p.TenantId == r.TenantId && !p.EnabledModulesJson.Contains(CampaignsModule.JsonToken))
            )
            .OrderBy(r => r.CreatedAtUtc)
            .Take(batchSize)
            .Select(r => new StaleRunRef(r.TenantId, r.Id))
            .ToListAsync(ct);

    public Task<bool> ExistsAsync(Guid tenantId, Guid runId, CancellationToken ct = default) =>
        db.CampaignRuns.IgnoreQueryFilters().AnyAsync(r => r.TenantId == tenantId && r.Id == runId, ct);

    public Task<Guid?> GetScheduleIdAsync(Guid tenantId, Guid runId, CancellationToken ct = default) =>
        db
            .CampaignRuns.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.Id == runId)
            .Select(r => r.ScheduleId)
            .FirstOrDefaultAsync(ct);

    // CMP-016: candado de aplicación atado a la transacción que abre Wolverine; se suelta al confirmar o deshacer.
    public Task LockFreeChannelOpeningsAsync(Guid tenantId, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is null)
            return Task.CompletedTask;
        var resource = $"campaigns-free-channel-open:{tenantId:N}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            DECLARE @result int;
            EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
            IF @result < 0 THROW 51000, 'The campaign run opening could not be serialized.', 1;
            """,
            ct
        );
    }

    public Task<int> CountOpenFreeChannelRunsAsync(Guid tenantId, CancellationToken ct = default) =>
        db
            .CampaignRuns.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && (r.Status == CampaignRunStatus.Created || r.Status == CampaignRunStatus.Dispatching)
            )
            .CountAsync(
                r =>
                    r.Recipients.Any(x =>
                        (x.Channel == CampaignChannel.Push || x.Channel == CampaignChannel.InApp)
                        && x.State != DispatchState.Skipped
                    ),
                ct
            );

    // Por lotes de clientes: una consulta agregada por lote (seek en IX_CampaignRecipients_TenantId_Channel_ContactRef).
    public async Task<IReadOnlyDictionary<string, RecipientSendCount>> CountRecentSendsAsync(
        Guid tenantId,
        CampaignChannel channel,
        IReadOnlyCollection<string> contactRefs,
        FrequencyWindow window,
        CancellationToken ct = default
    )
    {
        var counts = new Dictionary<string, RecipientSendCount>(StringComparer.Ordinal);
        foreach (var batch in contactRefs.Distinct(StringComparer.Ordinal).Chunk(RecentSendsBatchSize))
        {
            var rows = await (
                from unit in db.CampaignRecipients.IgnoreQueryFilters()
                join run in db.CampaignRuns.IgnoreQueryFilters() on unit.RunId equals run.Id
                where
                    unit.TenantId == tenantId
                    && unit.Channel == channel
                    && batch.Contains(unit.ContactRef)
                    && unit.State != DispatchState.Skipped
                    && unit.State != DispatchState.Failed
                    && unit.State != DispatchState.Unknown
                    && run.TenantId == tenantId
                    && run.CreatedAtUtc >= window.SevenDaysStartUtc
                group run.CreatedAtUtc by unit.ContactRef into sent
                select new
                {
                    ContactRef = sent.Key,
                    LastSevenDays = sent.Count(),
                    Today = sent.Sum(createdAt => createdAt >= window.TodayStartUtc ? 1 : 0),
                }
            ).ToListAsync(ct);
            foreach (var row in rows)
                counts[row.ContactRef] = new RecipientSendCount(row.Today, row.LastSevenDays);
        }
        return counts;
    }

    public async Task<PushTokenOutcomes> CountPushTokenOutcomesAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken ct = default
    )
    {
        var attempted = db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(x =>
                x.TenantId == tenantId
                && x.RunId == runId
                && x.Channel == CampaignChannel.Push
                && x.State != DispatchState.Skipped
            );
        return new PushTokenOutcomes(
            await attempted.CountAsync(ct),
            await attempted.CountAsync(x => x.Reason == TokenInvalidReason, ct)
        );
    }

    // Una consulta agregada por run (seek en el índice del run).
    public async Task<IReadOnlyDictionary<CampaignChannel, int>> CountAcceptedFreeChannelUnitsAsync(
        Guid tenantId,
        Guid runId,
        CancellationToken ct = default
    )
    {
        var rows = await db
            .CampaignRecipients.IgnoreQueryFilters()
            .Where(x =>
                x.TenantId == tenantId
                && x.RunId == runId
                && (x.Channel == CampaignChannel.Push || x.Channel == CampaignChannel.InApp)
                && (x.State == DispatchState.Accepted || x.State == DispatchState.Delivered)
            )
            .GroupBy(x => x.Channel)
            .Select(g => new { Channel = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        return rows.ToDictionary(row => row.Channel, row => row.Count);
    }

    private const int RecentSendsBatchSize = 1000;

    // Motivo con el que Notification informa un token que el proveedor ya no acepta.
    private const string TokenInvalidReason = "token_invalid";
}
