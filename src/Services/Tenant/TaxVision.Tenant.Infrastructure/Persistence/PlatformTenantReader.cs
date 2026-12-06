using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Tenant.Application.Tenants.Platform;
using TaxVision.Tenant.Domain.Enums;

namespace TaxVision.Tenant.Infrastructure.Persistence;

/// <summary>Lecturas de la consola sobre la tabla de oficinas y sus proyecciones locales (V2-F5).</summary>
public sealed class PlatformTenantReader(TenantDbContext db) : IPlatformTenantReader
{
    public async Task<PlatformTenantPage> ListAsync(
        PlatformTenantFilter filter,
        int page,
        int pageSize,
        CancellationToken ct = default
    )
    {
        var rows = Filtered(filter);
        var total = await rows.CountAsync(ct);
        var items = await Sorted(rows, filter.Sort).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(ct);
        return new PlatformTenantPage(items.Select(ToItem).ToList(), total, page, pageSize);
    }

    public async Task<IReadOnlyList<PlatformTenantListItem>> ListForExportAsync(
        PlatformTenantFilter filter,
        int take,
        CancellationToken ct = default
    )
    {
        var items = await Sorted(Filtered(filter), filter.Sort).Take(take).ToListAsync(ct);
        return items.Select(ToItem).ToList();
    }

    public Task<bool> ExistsAsync(Guid tenantId, CancellationToken ct = default) => IsCustomerTenantAsync(tenantId, ct);

    public async Task<PlatformTenantDetail?> GetDetailAsync(Guid tenantId, CancellationToken ct = default)
    {
        var row = await Rows().Where(r => r.Id == tenantId).FirstOrDefaultAsync(ct);
        if (row is null)
            return null;

        var last = (await GetStatusHistoryAsync(tenantId, 1, ct))?.FirstOrDefault();
        var retention = await db
            .Tenants.AsNoTracking()
            .Where(t => t.Id == tenantId && t.ClosedAtUtc != null)
            .Select(t => new PlatformTenantRetention(
                t.ClosedAtUtc,
                t.ExportWindowEndsAtUtc,
                t.PurgeScheduledAtUtc,
                t.PurgeRequestedAtUtc,
                t.PurgeHoldReason
            ))
            .FirstOrDefaultAsync(ct);
        var item = ToItem(row);
        return new PlatformTenantDetail(
            item.Id,
            item.Name,
            item.Subdomain,
            item.Status,
            row.Status == EnumTenantStatus.TenantStatus.Active,
            item.CommercialStatus,
            item.PlanCode,
            item.BillingHeld,
            item.BillingHeldAtUtc,
            item.CreatedAtUtc,
            row.UpdatedAtUtc,
            item.DefaultTimeZoneId,
            item.Version,
            last,
            retention
        );
    }

    public async Task<IReadOnlyList<TenantStatusChangeResponse>?> GetStatusHistoryAsync(
        Guid tenantId,
        int take,
        CancellationToken ct = default
    )
    {
        if (!await IsCustomerTenantAsync(tenantId, ct))
            return null;

        var rows = await db
            .TenantStatusChanges.AsNoTracking()
            .Where(c => c.TenantId == tenantId)
            .OrderByDescending(c => c.ChangedAtUtc)
            .ThenByDescending(c => c.TenantVersion)
            .Take(take)
            .ToListAsync(ct);

        return rows.Select(c => new TenantStatusChangeResponse(
                c.Id,
                c.FromStatus.ToString(),
                c.ToStatus.ToString(),
                c.Reason,
                c.ReasonCode,
                c.TicketId,
                c.ChangedByUserId,
                c.ChangedAtUtc,
                c.TenantVersion
            ))
            .ToList();
    }

    private Task<bool> IsCustomerTenantAsync(Guid tenantId, CancellationToken ct) =>
        db.Tenants.AsNoTracking().AnyAsync(t => t.Id == tenantId && t.Kind == TenantKind.Customer, ct);

    // Oficinas de clientes con su estado comercial de la proyección local (puede faltar en una oficina nueva).
    private IQueryable<DirectoryRow> Rows() =>
        from tenant in db.Tenants.AsNoTracking()
        join projection in db.TenantPlanCodeProjections.IgnoreQueryFilters().AsNoTracking()
            on tenant.Id equals projection.TenantId
            into projections
        from projection in projections.DefaultIfEmpty()
        where tenant.Kind == TenantKind.Customer
        select new DirectoryRow
        {
            Id = tenant.Id,
            Name = tenant.Name,
            Subdomain = tenant.SubDomain,
            Status = tenant.Status,
            CommercialStatus = projection == null ? null : projection.SubscriptionStatus,
            PlanCode = projection == null ? null : projection.PlanCode,
            BillingHeldAtUtc = projection == null ? null : projection.BillingHeldAtUtc,
            CreatedAtUtc = tenant.CreatedAtUtc,
            UpdatedAtUtc = tenant.UpdatedAtUtc,
            DefaultTimeZoneId = tenant.DefaultTimeZoneId,
            Version = tenant.Version,
        };

    private IQueryable<DirectoryRow> Filtered(PlatformTenantFilter filter)
    {
        var rows = Rows();
        if (filter.Search is { } search)
        {
            var subdomain = search.ToLowerInvariant();
            rows = rows.Where(r => r.Name.Contains(search) || r.Subdomain.Contains(subdomain));
        }
        if (filter.Ids is { Count: > 0 } ids)
        {
            var wanted = ids.Distinct().ToList();
            rows = rows.Where(r => wanted.Contains(r.Id));
        }
        if (filter.Status is { } status)
            rows = rows.Where(r => r.Status == status);
        if (filter.CommercialStatus is { } commercial)
            rows = rows.Where(r => r.CommercialStatus == commercial);
        if (filter.PlanCode is { } plan)
            rows = rows.Where(r => r.PlanCode == plan);
        if (filter.BillingHeld is { } held)
            rows = held ? rows.Where(r => r.BillingHeldAtUtc != null) : rows.Where(r => r.BillingHeldAtUtc == null);
        if (filter.CreatedFromUtc is { } from)
            rows = rows.Where(r => r.CreatedAtUtc >= from);
        if (filter.CreatedToUtc is { } to)
            rows = rows.Where(r => r.CreatedAtUtc <= to);
        return rows;
    }

    // El id desempata para que la paginación sea estable.
    private static IQueryable<DirectoryRow> Sorted(IQueryable<DirectoryRow> rows, string? sort) =>
        sort switch
        {
            "-name" => rows.OrderByDescending(r => r.Name).ThenBy(r => r.Id),
            "subdomain" => rows.OrderBy(r => r.Subdomain).ThenBy(r => r.Id),
            "-subdomain" => rows.OrderByDescending(r => r.Subdomain).ThenBy(r => r.Id),
            "created" => rows.OrderBy(r => r.CreatedAtUtc).ThenBy(r => r.Id),
            "-created" => rows.OrderByDescending(r => r.CreatedAtUtc).ThenBy(r => r.Id),
            _ => rows.OrderBy(r => r.Name).ThenBy(r => r.Id),
        };

    private static PlatformTenantListItem ToItem(DirectoryRow row) =>
        new(
            row.Id,
            row.Name,
            row.Subdomain,
            row.Status.ToString(),
            row.CommercialStatus,
            row.PlanCode,
            row.BillingHeldAtUtc is not null,
            row.BillingHeldAtUtc,
            row.CreatedAtUtc,
            row.DefaultTimeZoneId,
            row.Version
        );

    private sealed class DirectoryRow
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = default!;
        public string Subdomain { get; init; } = default!;
        public EnumTenantStatus.TenantStatus Status { get; init; }
        public string? CommercialStatus { get; init; }
        public string? PlanCode { get; init; }
        public DateTime? BillingHeldAtUtc { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime UpdatedAtUtc { get; init; }
        public string DefaultTimeZoneId { get; init; } = default!;
        public long Version { get; init; }
    }
}
