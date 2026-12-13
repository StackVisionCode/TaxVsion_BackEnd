using Microsoft.EntityFrameworkCore;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.ContactPoints;
using TaxVision.Customer.Domain.Erasure;
using TaxVision.Customer.Domain.Privacy;
using TaxVision.Customer.Infrastructure.Persistence;

namespace TaxVision.Customer.Infrastructure.Erasure;

/// <summary>
/// PB-07: corridas de "Delete client" y el borrado de lo que Customer guarda del cliente. Tenant explícito en cada
/// consulta (los acuses llegan sin TenantContext).
/// </summary>
internal sealed class CustomerErasureStore(CustomerDbContext db) : ICustomerErasureStore
{
    public async Task AddAsync(CustomerErasure erasure, CancellationToken ct) =>
        await db.Set<CustomerErasure>().AddAsync(erasure, ct);

    public Task<CustomerErasure?> GetLatestAsync(Guid tenantId, Guid customerId, CancellationToken ct) =>
        db.Set<CustomerErasure>()
            .IgnoreQueryFilters()
            .Include(e => e.Steps)
            .Where(e => e.TenantId == tenantId && e.CustomerId == customerId)
            .OrderByDescending(e => e.RequestedAtUtc)
            .FirstOrDefaultAsync(ct);

    // UPDLOCK pone en fila los acuses hasta el commit, también entre réplicas. Sin él chocan por la RowVersion y los
    // reintentos tardan minutos o se agotan.
    public Task<CustomerErasure?> GetForAcknowledgementAsync(Guid tenantId, Guid erasureId, CancellationToken ct) =>
        db.Set<CustomerErasure>()
            .FromSqlInterpolated(
                $"SELECT * FROM CustomerErasures WITH (UPDLOCK, ROWLOCK) WHERE Id = {erasureId} AND TenantId = {tenantId}"
            )
            .IgnoreQueryFilters()
            .Include(e => e.Steps)
            .FirstOrDefaultAsync(ct);

    public async Task<CustomerErasureEmails> GetEmailsAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        var emails = await db
            .Customers.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.Id == customerId && c.PrimaryEmail != null)
            .Select(c => c.PrimaryEmail!.NormalizedValue)
            .ToListAsync(ct);
        emails.AddRange(
            await db
                .CustomerContactPoints.IgnoreQueryFilters()
                .Where(c => c.TenantId == tenantId && c.CustomerId == customerId && c.Type == ContactPointType.Email)
                .Select(c => c.NormalizedValue)
                .ToListAsync(ct)
        );
        emails = emails
            .Select(e => e.Trim().ToLowerInvariant())
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        if (emails.Count == 0)
            return new CustomerErasureEmails([], []);

        // Otro cliente vivo (sin anonimizar) de la misma oficina con el mismo correo.
        var shared = await db
            .Customers.IgnoreQueryFilters()
            .Where(c =>
                c.TenantId == tenantId
                && c.Id != customerId
                && c.AnonymizedAtUtc == null
                && c.PrimaryEmail != null
                && emails.Contains(c.PrimaryEmail.NormalizedValue)
            )
            .Select(c => c.PrimaryEmail!.NormalizedValue)
            .ToListAsync(ct);
        shared.AddRange(
            await db
                .CustomerContactPoints.IgnoreQueryFilters()
                .Where(p =>
                    p.TenantId == tenantId
                    && p.CustomerId != customerId
                    && p.Type == ContactPointType.Email
                    && emails.Contains(p.NormalizedValue)
                    && db.Customers.IgnoreQueryFilters()
                        .Any(c => c.TenantId == tenantId && c.Id == p.CustomerId && c.AnonymizedAtUtc == null)
                )
                .Select(p => p.NormalizedValue)
                .ToListAsync(ct)
        );
        var sharedSet = shared.Select(e => e.Trim().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        return new CustomerErasureEmails(
            emails.Where(e => !sharedSet.Contains(e)).ToList(),
            emails.Where(sharedSet.Contains).ToList()
        );
    }

    public async Task<long> EraseOwnedDataAsync(Guid tenantId, Guid customerId, CancellationToken ct)
    {
        long touched = 0;
        var relationIds = db
            .CustomerRelations.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
            .Select(r => r.Id);

        // Hijas primero: el perfil fiscal de la relación y el del cliente no tienen cascada.
        touched += await db
            .CustomerRelationFiscalProfiles.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && relationIds.Contains(p.CustomerRelationId))
            .ExecuteDeleteAsync(ct);
        touched += await db
            .CustomerRelations.IgnoreQueryFilters()
            .Where(r => r.TenantId == tenantId && r.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        touched += await db
            .CustomerFiscalProfiles.IgnoreQueryFilters()
            .Where(p => p.TenantId == tenantId && p.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        touched += await db
            .CustomerAddresses.IgnoreQueryFilters()
            .Where(a => a.TenantId == tenantId && a.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);
        touched += await db
            .CustomerContactPoints.IgnoreQueryFilters()
            .Where(c => c.TenantId == tenantId && c.CustomerId == customerId)
            .ExecuteDeleteAsync(ct);

        // La fecha en claro de la transición y la huella de la fecha.
        touched += await db
            .Customers.IgnoreQueryFilters()
            .Where(c =>
                c.TenantId == tenantId
                && c.Id == customerId
                && (
                    EF.Property<DateOnly?>(c, DateOfBirthColumns.Legacy) != null
                    || EF.Property<string?>(c, DateOfBirthColumns.Index) != null
                )
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(c => EF.Property<DateOnly?>(c, DateOfBirthColumns.Legacy), (DateOnly?)null)
                        .SetProperty(c => EF.Property<string?>(c, DateOfBirthColumns.Index), (string?)null),
                ct
            );

        // Filas de importación: queda el resultado, sin el nombre ni los mensajes.
        touched += await db
            .CustomerImportRows.IgnoreQueryFilters()
            .Where(r =>
                r.TenantId == tenantId
                && r.ResultingCustomerId == customerId
                && (r.DisplayName != null || r.Message != null || r.Warnings != null)
            )
            .ExecuteUpdateAsync(
                s =>
                    s.SetProperty(r => r.DisplayName, (string?)null)
                        .SetProperty(r => r.Message, (string?)null)
                        .SetProperty(r => r.Warnings, (string?)null),
                ct
            );
        return touched;
    }
}

/// <summary>PB-07: bandeja de solicitudes de privacidad y la fila de reglas.</summary>
internal sealed class PrivacyRequestRepository(CustomerDbContext db) : IPrivacyRequestRepository
{
    public async Task AddAsync(PrivacyRequest request, CancellationToken ct) =>
        await db.Set<PrivacyRequest>().AddAsync(request, ct);

    public Task<PrivacyRequest?> GetByIdAsync(Guid tenantId, Guid id, CancellationToken ct) =>
        db.Set<PrivacyRequest>()
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(r => r.TenantId == tenantId && r.Id == id, ct);

    public async Task<IReadOnlyList<PrivacyRequestRow>> ListAsync(
        Guid tenantId,
        bool includeClosed,
        CancellationToken ct
    )
    {
        var query = db.Set<PrivacyRequest>().IgnoreQueryFilters().AsNoTracking().Where(r => r.TenantId == tenantId);
        if (!includeClosed)
            query = query.Where(r =>
                r.Status == PrivacyRequestStatus.Open || r.Status == PrivacyRequestStatus.InProgress
            );

        var rows = await query
            .OrderBy(r => r.Status == PrivacyRequestStatus.Completed || r.Status == PrivacyRequestStatus.Rejected)
            .ThenBy(r => r.DueOn)
            .ThenBy(r => r.Id)
            .Take(500)
            .Select(r => new
            {
                Request = r,
                Name = db
                    .Customers.IgnoreQueryFilters()
                    .Where(c => c.TenantId == tenantId && c.Id == r.CustomerId)
                    .Select(c => c.DisplayName)
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);
        return rows.Select(x => new PrivacyRequestRow(x.Request, x.Name ?? string.Empty)).ToList();
    }

    public async Task<PrivacySettings> GetSettingsAsync(CancellationToken ct)
    {
        var settings = await db.Set<PrivacySettings>()
            .FirstOrDefaultAsync(s => s.Id == PrivacySettings.SingletonId, ct);
        if (settings is not null)
            return settings;

        // La migración siembra la fila; si falta, se recrea con los valores por defecto.
        settings = PrivacySettings.Defaults();
        await db.Set<PrivacySettings>().AddAsync(settings, ct);
        return settings;
    }

    public Task<bool> HasOpenStaffRequestAsync(Guid tenantId, Guid staffUserId, CancellationToken ct) =>
        db.Set<PrivacyRequest>()
            .IgnoreQueryFilters()
            .AnyAsync(
                r =>
                    r.TenantId == tenantId
                    && r.StaffUserId == staffUserId
                    && (r.Status == PrivacyRequestStatus.Open || r.Status == PrivacyRequestStatus.InProgress),
                ct
            );
}
