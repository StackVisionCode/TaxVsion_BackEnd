using Microsoft.EntityFrameworkCore;
using TaxVision.Calendar.Application.Appointments.Exports;
using TaxVision.Calendar.Domain.Appointments;

namespace TaxVision.Calendar.Infrastructure.Persistence.Repositories;

/// <summary>
/// CP-08: citas de la oficina para su exportación. IgnoreQueryFilters + tenant explícito (scope de Wolverine sin
/// tenant ambiental). Solo lectura.
/// </summary>
public sealed class AppointmentOfficeExportReader(CalendarDbContext context) : IAppointmentOfficeExportReader
{
    public Task<int> CountAsync(Guid tenantId, CancellationToken ct = default) => Appointments(tenantId).CountAsync(ct);

    public async Task<IReadOnlyList<Appointment>> ReadPageAsync(
        Guid tenantId,
        int pageIndex,
        int pageSize,
        CancellationToken ct = default
    ) =>
        await Appointments(tenantId)
            .Include(a => a.Attendees)
            .Include(a => a.Exceptions)
            .OrderBy(a => a.CreatedAtUtc)
            .ThenBy(a => a.Id)
            .Skip(pageIndex * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .AsNoTracking()
            .ToListAsync(ct);

    public async Task<IReadOnlyDictionary<Guid, string>> TypeNamesAsync(
        Guid tenantId,
        CancellationToken ct = default
    ) =>
        await context
            .AppointmentTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == tenantId)
            .AsNoTracking()
            .ToDictionaryAsync(t => t.Id, t => t.Name, ct);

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

    private IQueryable<Appointment> Appointments(Guid tenantId) =>
        context.Appointments.IgnoreQueryFilters().Where(a => a.TenantId == tenantId);
}
