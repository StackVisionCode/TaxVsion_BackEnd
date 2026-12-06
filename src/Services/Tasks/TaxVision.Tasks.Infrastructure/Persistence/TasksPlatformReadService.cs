using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tasks.Application.Platform;
using TaxVision.Tasks.ClientForms.Application.Requests.Commands;
using TaxVision.Tasks.ClientForms.Domain.Requests;
using TaxVision.Tasks.Domain.Tasks;

namespace TaxVision.Tasks.Infrastructure.Persistence;

/// <summary>
/// V2-F5-L06: lecturas de la consola sobre una oficina. El token es del operador (tenant Platform), así que se saltan
/// los filtros ambientales y se filtra por la oficina de la ruta. La papelera se cuenta aparte.
/// </summary>
public sealed class TasksPlatformReadService(TasksDbContext db) : ITasksPlatformReadService
{
    private const int MaxPageSize = 100;

    public async Task<TasksTenantSummaryResponse> GetTenantSummaryAsync(Guid tenantId, CancellationToken ct)
    {
        var tasks = await db
            .Tasks.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId)
            .GroupBy(t => new { t.Status, InTrash = t.DeletedAtUtc != null })
            .Select(g => new
            {
                g.Key.Status,
                g.Key.InTrash,
                Count = g.Count(),
            })
            .ToListAsync(ct);
        var forms = await db
            .FormRequests.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId)
            .GroupBy(r => r.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToListAsync(ct);

        var live = tasks.Where(t => !t.InTrash).ToList();
        int Tasks(params TaskItemStatus[] statuses) => live.Where(t => statuses.Contains(t.Status)).Sum(t => t.Count);
        int Forms(FormRequestStatus status) => forms.Where(f => f.Status == status).Sum(f => f.Count);

        return new TasksTenantSummaryResponse(
            live.Sum(t => t.Count),
            Tasks(TaskItemStatus.NotStarted, TaskItemStatus.InProgress, TaskItemStatus.WaitingOnClient),
            Tasks(TaskItemStatus.Completed),
            Tasks(TaskItemStatus.Cancelled),
            tasks.Where(t => t.InTrash).Sum(t => t.Count),
            forms.Sum(f => f.Count),
            Forms(FormRequestStatus.Pending),
            Forms(FormRequestStatus.Submitted),
            Forms(FormRequestStatus.Returned),
            Forms(FormRequestStatus.Completed),
            Forms(FormRequestStatus.Cancelled)
        );
    }

    public async Task<PagedResult<FormRevealAuditEntryResponse>> ListRevealAuditAsync(
        Guid tenantId,
        int page,
        int size,
        CancellationToken ct
    )
    {
        page = Math.Max(page, 1);
        size = Math.Clamp(size, 1, MaxPageSize);
        var query = db
            .FormAuditEntries.AsNoTracking()
            .IgnoreQueryFilters()
            .Where(e => e.TenantId == tenantId && e.Action == RevealFormSensitiveAnswerHandler.Action);

        var total = await query.CountAsync(ct);
        // Proyección cerrada: IP, navegador y DetailsJson nunca salen de la base.
        var items = await query
            .OrderByDescending(e => e.OccurredAtUtc)
            .ThenByDescending(e => e.Id)
            .Skip((page - 1) * size)
            .Take(size)
            .Select(e => new FormRevealAuditEntryResponse(e.FormRequestId, e.ActorUserId, e.Outcome, e.OccurredAtUtc))
            .ToListAsync(ct);
        return new PagedResult<FormRevealAuditEntryResponse>(items, page, size, total);
    }
}
