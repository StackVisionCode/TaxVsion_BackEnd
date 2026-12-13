using Microsoft.EntityFrameworkCore;
using TaxVision.Sms.Application.Messages.Exports;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;

namespace TaxVision.Sms.Infrastructure.Persistence;

/// <summary>
/// CP-08: SMS y bajas de la oficina para su exportación. IgnoreQueryFilters + tenant explícito (scope de Wolverine
/// sin tenant ambiental). Solo lectura.
/// </summary>
public sealed class SmsOfficeExportReader(SmsDbContext db) : ISmsOfficeExportReader
{
    public Task<int> CountMessagesAsync(Guid tenantId, CancellationToken ct = default) =>
        Messages(tenantId).CountAsync(ct);

    public async Task<IReadOnlyList<SmsExportMessageRow>> ReadMessagesAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var page = await Messages(tenantId)
            .OrderBy(m => m.CreatedAtUtc)
            .ThenBy(m => m.Id)
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .Select(m => new
            {
                m.Id,
                m.CreatedAtUtc,
                m.CustomerId,
                m.RecipientName,
                m.To,
                m.Body,
                m.Status,
                m.Segments,
                m.SourceContext,
                m.SentByUserId,
                m.DeliveredAtUtc,
                m.FailedAtUtc,
                m.FailureReason,
                Media = m.Media.Select(media => media.FileName ?? media.ContentType).ToList(),
            })
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync(ct);

        return page.Select(m => new SmsExportMessageRow(
                m.Id,
                m.CreatedAtUtc,
                m.CustomerId,
                m.RecipientName,
                m.To,
                m.Body,
                m.Status.ToString(),
                m.Segments,
                m.SourceContext,
                m.SentByUserId,
                m.DeliveredAtUtc,
                m.FailedAtUtc,
                m.FailureReason,
                m.Media
            ))
            .ToList();
    }

    public async Task<IReadOnlyList<SmsExportOptOutRow>> ReadOptOutsAsync(Guid tenantId, CancellationToken ct = default)
    {
        var rows = await db.Set<SmsOptOut>()
            .IgnoreQueryFilters()
            .Where(o => o.TenantId == tenantId)
            .OrderBy(o => o.UpdatedAtUtc)
            .Select(o => new
            {
                o.CustomerId,
                o.PhoneE164,
                o.Status,
                o.LastKeyword,
                o.OptedOutAtUtc,
                o.OptedInAtUtc,
            })
            .AsNoTracking()
            .ToListAsync(ct);

        return rows.Select(o => new SmsExportOptOutRow(
                o.CustomerId,
                o.PhoneE164,
                o.Status.ToString(),
                o.LastKeyword,
                o.OptedOutAtUtc,
                o.OptedInAtUtc
            ))
            .ToList();
    }

    private IQueryable<SmsMessage> Messages(Guid tenantId) =>
        db.Set<SmsMessage>().IgnoreQueryFilters().Where(m => m.TenantId == tenantId);
}
