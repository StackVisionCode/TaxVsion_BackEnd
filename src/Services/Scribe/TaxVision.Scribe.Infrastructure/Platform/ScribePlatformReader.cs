using BuildingBlocks.Common;
using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Infrastructure.Persistence;

namespace TaxVision.Scribe.Infrastructure.Platform;

// IgnoreQueryFilters: lecturas de plataforma (solo PlatformAdmin), cruzan oficinas a propósito. Nunca se lee el
// contenido de las versiones: solo números, estados y fechas.
public sealed class ScribePlatformReader(ScribeDbContext db) : IScribePlatformReader
{
    public async Task<IReadOnlyList<TemplateRow>> ListSystemTemplatesAsync(CancellationToken ct) =>
        await RowsAsync(Templates().Where(t => t.Scope == TemplateScope.System), ct);

    public Task<EmailTemplate?> FindSystemTemplateAsync(Guid templateId, CancellationToken ct) =>
        db
            .EmailTemplates.IgnoreQueryFilters()
            .AsNoTracking()
            .Include(t => t.Versions)
                .ThenInclude(v => v.VariableDefinitions)
            .FirstOrDefaultAsync(t => t.Id == templateId && t.Scope == TemplateScope.System, ct);

    public async Task<IReadOnlyList<SystemLayoutSummary>> ListSystemLayoutsAsync(CancellationToken ct)
    {
        var rows = await db
            .EmailLayouts.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Scope == TemplateScope.System)
            .Select(l => new
            {
                l.Id,
                l.LayoutKey,
                l.Name,
                l.Status,
                VersionCount = l.Versions.Count,
                Published = l
                    .Versions.Where(v => v.Status == EmailVersionStatus.Published)
                    .Select(v => new { v.VersionNumber, v.PublishedAtUtc })
                    .FirstOrDefault(),
                l.UpdatedAtUtc,
            })
            .ToListAsync(ct);
        return rows.Select(l => new SystemLayoutSummary(
                l.Id,
                l.LayoutKey.Value,
                l.Name,
                l.Status.ToString(),
                l.VersionCount,
                l.Published?.VersionNumber,
                l.Published?.PublishedAtUtc,
                l.UpdatedAtUtc
            ))
            .OrderBy(l => l.LayoutKey, StringComparer.Ordinal)
            .ToList();
    }

    public async Task<PagedResult<TemplateRow>> ListTenantTemplatesAsync(
        Guid tenantId,
        int page,
        int size,
        CancellationToken ct
    )
    {
        var templates = Templates().Where(t => t.Scope == TemplateScope.Tenant && t.TenantId == tenantId);
        var total = await templates.CountAsync(ct);
        var items = await RowsAsync(
            templates.OrderBy(t => t.CreatedAtUtc).ThenBy(t => t.Id).Skip((page - 1) * size).Take(size),
            ct
        );
        return new PagedResult<TemplateRow>(items, page, size, total);
    }

    private IQueryable<EmailTemplate> Templates() => db.EmailTemplates.IgnoreQueryFilters().AsNoTracking();

    // Se proyectan columnas crudas y se arma la fila en memoria. El nombre se lee para las de sistema; el handler de
    // oficina no lo expone.
    private static async Task<List<TemplateRow>> RowsAsync(IQueryable<EmailTemplate> templates, CancellationToken ct)
    {
        var rows = await templates
            .Select(t => new
            {
                t.Id,
                t.TemplateKey,
                t.Name,
                t.Channel,
                t.Status,
                t.DispatchScopeOverride,
                VersionCount = t.Versions.Count,
                Published = t
                    .Versions.Where(v => v.Status == EmailVersionStatus.Published)
                    .Select(v => new { v.VersionNumber, v.PublishedAtUtc })
                    .FirstOrDefault(),
                Latest = t
                    .Versions.OrderByDescending(v => v.VersionNumber)
                    .Select(v => (EmailVersionStatus?)v.Status)
                    .FirstOrDefault(),
                t.CreatedAtUtc,
                t.UpdatedAtUtc,
            })
            .ToListAsync(ct);
        return rows.Select(t => new TemplateRow(
                t.Id,
                t.TemplateKey.Value,
                t.Name,
                t.Channel.ToString(),
                t.Status.ToString(),
                t.DispatchScopeOverride,
                t.VersionCount,
                t.Published?.VersionNumber,
                t.Published?.PublishedAtUtc,
                t.Latest?.ToString(),
                t.CreatedAtUtc,
                t.UpdatedAtUtc
            ))
            .ToList();
    }
}
