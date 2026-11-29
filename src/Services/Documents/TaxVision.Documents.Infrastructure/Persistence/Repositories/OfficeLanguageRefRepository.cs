using Microsoft.EntityFrameworkCore;
using TaxVision.Documents.Application.Abstractions;
using TaxVision.Documents.Domain.Offices;

namespace TaxVision.Documents.Infrastructure.Persistence.Repositories;

/// <summary>OfficeLanguageRef no es ITenantOwned (sin filtro global): se consulta por TenantId explícito.</summary>
public sealed class OfficeLanguageRefRepository(DocumentsDbContext db) : IOfficeLanguageRefRepository
{
    public Task<OfficeLanguageRef?> GetAsync(Guid tenantId, CancellationToken ct = default) =>
        db.OfficeLanguageRefs.FirstOrDefaultAsync(x => x.TenantId == tenantId, ct);

    public async Task AddAsync(OfficeLanguageRef language, CancellationToken ct = default) =>
        await db.OfficeLanguageRefs.AddAsync(language, ct);
}
