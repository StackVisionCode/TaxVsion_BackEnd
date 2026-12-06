using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Legal;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Legal;
using TaxVision.CloudStorage.Infrastructure.Persistence.Configurations;

namespace TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

/// <summary>
/// Avisos DMCA de una oficina para la consola (el operador no tiene esa oficina en el token: filtro explícito). La
/// categoría sale de la columna calculada del archivo; el nombre nunca se lee.
/// </summary>
public sealed class DmcaNoticeListReader(CloudStorageDbContext db) : IDmcaNoticeListReader
{
    public async Task<DmcaNoticePage> ListAsync(
        Guid tenantId,
        DmcaNoticeStatus? status,
        int page,
        int pageSize,
        CancellationToken ct
    )
    {
        var notices = db.DmcaNotices.IgnoreQueryFilters().AsNoTracking().Where(n => n.TenantId == tenantId);
        if (status is { } wanted)
            notices = notices.Where(n => n.Status == wanted);

        var total = await notices.CountAsync(ct);
        var rows = await notices
            .OrderByDescending(n => n.RegisteredAtUtc)
            .ThenBy(n => n.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(n => new
            {
                n.Id,
                n.FileId,
                n.Status,
                n.RegisteredAtUtc,
                n.CounterNoticeSubmittedAtUtc,
                n.ResolvedAtUtc,
                Category = db
                    .Files.IgnoreQueryFilters()
                    .Where(f => f.TenantId == tenantId && f.Id == n.FileId)
                    .Select(f => EF.Property<string>(f, FileObjectConfiguration.CategoryColumn))
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return new DmcaNoticePage(
            rows.Select(r => new DmcaNoticeListItem(
                    r.Id,
                    r.FileId,
                    r.Category ?? StorageCategories.Others,
                    r.Status.ToString(),
                    r.RegisteredAtUtc,
                    r.CounterNoticeSubmittedAtUtc,
                    r.ResolvedAtUtc
                ))
                .ToList(),
            page,
            pageSize,
            total
        );
    }
}
