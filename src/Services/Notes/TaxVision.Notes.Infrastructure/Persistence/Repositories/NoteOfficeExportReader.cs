using Microsoft.EntityFrameworkCore;
using TaxVision.Notes.Application.Notes.Exports;
using TaxVision.Notes.Domain.Notes;

namespace TaxVision.Notes.Infrastructure.Persistence.Repositories;

/// <summary>
/// CP-08: notas de la oficina para su exportación. IgnoreQueryFilters + tenant explícito (scope de Wolverine sin
/// tenant ambiental). Solo lectura.
/// </summary>
public sealed class NoteOfficeExportReader(NotesDbContext context) : INoteOfficeExportReader
{
    public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) => Notes(tenantId).CountAsync(ct);

    public async Task<IReadOnlyList<Note>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    ) =>
        await Notes(tenantId)
            .Include(n => n.Attachments)
            .OrderBy(n => n.CreatedAtUtc)
            .ThenBy(n => n.Id)
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, string>> CustomerNamesAsync(
        Guid tenantId,
        CancellationToken ct = default
    )
    {
        var names = await context
            .CustomerDirectoryEntries.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.DisplayName != null)
            .AsNoTracking()
            .Select(c => new { c.CustomerId, c.DisplayName })
            .ToListAsync(ct);
        return names.GroupBy(c => c.CustomerId).ToDictionary(g => g.Key, g => g.First().DisplayName!);
    }

    private IQueryable<Note> Notes(Guid tenantId) =>
        context.Notes.IgnoreQueryFilters().Where(n => n.TenantId == tenantId);
}
