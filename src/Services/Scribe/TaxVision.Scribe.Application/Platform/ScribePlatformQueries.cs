using BuildingBlocks.Common;
using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Application.Platform;

// V2-F8-L13: Scribe en lectura para plataforma. Las plantillas de sistema son de TaxOffix; las de una oficina solo
// salen como metadatos (sin asunto, cuerpo, nombre ni variables).

public sealed record ListSystemTemplatesQuery(string? Q = null, int Page = 1, int PageSize = 50);

public sealed record GetSystemTemplateQuery(Guid TemplateId);

public sealed record ListSystemLayoutsQuery;

public sealed record GetSystemHeaderLogoQuery;

public sealed record GetSenderPolicyMatrixQuery;

public sealed record ListTenantTemplatesQuery(Guid TenantId, int Page = 1, int PageSize = 50);

/// <summary>Fila leída de la base para una plantilla (de sistema o de oficina).</summary>
public sealed record TemplateRow(
    Guid Id,
    string TemplateKey,
    string Name,
    string Channel,
    string Status,
    string? DispatchScopeOverride,
    int VersionCount,
    int? PublishedVersionNumber,
    DateTime? PublishedAtUtc,
    string? LatestVersionStatus,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc
);

/// <param name="ManagedByCode">La siembra el código: no se edita por la API.</param>
public sealed record SystemTemplateSummary(
    Guid Id,
    string TemplateKey,
    string Name,
    string Channel,
    string Status,
    bool ManagedByCode,
    bool Overridable,
    string? SenderPolicy,
    string? DispatchScopeOverride,
    int VersionCount,
    int? PublishedVersionNumber,
    DateTime? PublishedAtUtc,
    DateTime? UpdatedAtUtc
);

public sealed record SystemTemplateDetail(
    SystemTemplateSummary Template,
    IReadOnlyList<EmailTemplateVersionResponse> Versions
);

public sealed record SystemLayoutSummary(
    Guid Id,
    string LayoutKey,
    string Name,
    string Status,
    int VersionCount,
    int? PublishedVersionNumber,
    DateTime? PublishedAtUtc,
    DateTime? UpdatedAtUtc
);

/// <summary>Logo del encabezado de los correos de sistema: solo metadatos.</summary>
public sealed record SystemHeaderLogoResponse(
    bool Configured,
    string? ContentType,
    long? SizeBytes,
    DateTime? UpdatedAtUtc
);

/// <summary>Por dónde puede salir cada clave de sistema y el ajuste manual vigente.</summary>
public sealed record SenderPolicyRow(
    string TemplateKey,
    string Channel,
    string? SenderPolicy,
    bool Overridable,
    string? DispatchScopeOverride
);

/// <summary>Plantilla de una oficina como metadatos: clave del catálogo, canal, estados y fechas.</summary>
public sealed record TenantTemplateMetadata(
    Guid Id,
    string TemplateKey,
    string Channel,
    string Status,
    int VersionCount,
    int? PublishedVersionNumber,
    string? LatestVersionStatus,
    DateTime? PublishedAtUtc,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc
);

/// <summary>Lecturas que cruzan oficinas a propósito (solo PlatformAdmin).</summary>
public interface IScribePlatformReader
{
    Task<IReadOnlyList<TemplateRow>> ListSystemTemplatesAsync(CancellationToken ct);

    Task<EmailTemplate?> FindSystemTemplateAsync(Guid templateId, CancellationToken ct);

    Task<IReadOnlyList<SystemLayoutSummary>> ListSystemLayoutsAsync(CancellationToken ct);

    Task<PagedResult<TemplateRow>> ListTenantTemplatesAsync(Guid tenantId, int page, int size, CancellationToken ct);
}

public static class ScribePlatformPaging
{
    public const int MaxPageSize = 100;

    public static (int Page, int Size) Normalize(int page, int size) =>
        (Math.Clamp(page, 1, 10_000), size < 1 ? 50 : Math.Min(size, MaxPageSize));
}

internal static class SystemTemplateMapping
{
    public static SystemTemplateSummary ToSummary(TemplateRow row, TemplateKeyPolicy keyPolicy)
    {
        var key = TemplateKey.Create(row.TemplateKey);
        var known = key.IsSuccess && keyPolicy.IsKnown(key.Value);
        return new SystemTemplateSummary(
            row.Id,
            row.TemplateKey,
            row.Name,
            row.Channel,
            row.Status,
            known,
            known && keyPolicy.CanTenantOverride(key.Value),
            key.IsSuccess ? keyPolicy.SenderPolicyFor(key.Value)?.ToString() : null,
            row.DispatchScopeOverride,
            row.VersionCount,
            row.PublishedVersionNumber,
            row.PublishedAtUtc,
            row.UpdatedAtUtc
        );
    }
}

public static class ListSystemTemplatesHandler
{
    public static async Task<PagedResult<SystemTemplateSummary>> Handle(
        ListSystemTemplatesQuery query,
        IScribePlatformReader reader,
        TemplateKeyPolicy keyPolicy,
        CancellationToken ct
    )
    {
        var (page, size) = ScribePlatformPaging.Normalize(query.Page, query.PageSize);
        var prefix = query.Q?.Trim();
        var rows = (await reader.ListSystemTemplatesAsync(ct))
            .Where(r =>
                string.IsNullOrEmpty(prefix) || r.TemplateKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            )
            .OrderBy(r => r.TemplateKey, StringComparer.Ordinal)
            .ThenBy(r => r.Channel, StringComparer.Ordinal)
            .ToList();
        var items = rows.Skip((page - 1) * size)
            .Take(size)
            .Select(r => SystemTemplateMapping.ToSummary(r, keyPolicy))
            .ToList();
        return new PagedResult<SystemTemplateSummary>(items, page, size, rows.Count);
    }
}

public static class GetSystemTemplateHandler
{
    public static async Task<Result<SystemTemplateDetail>> Handle(
        GetSystemTemplateQuery query,
        IScribePlatformReader reader,
        TemplateKeyPolicy keyPolicy,
        CancellationToken ct
    )
    {
        // Una plantilla de oficina no se sirve por aquí (sin revelar que existe).
        var template = await reader.FindSystemTemplateAsync(query.TemplateId, ct);
        if (template is null)
            return Result.Failure<SystemTemplateDetail>(
                new Error("EmailTemplate.NotFound", "The template was not found.")
            );

        var published = template.Versions.FirstOrDefault(v => v.Status == Domain.EmailVersionStatus.Published);
        var row = new TemplateRow(
            template.Id,
            template.TemplateKey.Value,
            template.Name,
            template.Channel.ToString(),
            template.Status.ToString(),
            template.DispatchScopeOverride,
            template.Versions.Count,
            published?.VersionNumber,
            published?.PublishedAtUtc,
            template.Versions.OrderByDescending(v => v.VersionNumber).FirstOrDefault()?.Status.ToString(),
            template.CreatedAtUtc,
            template.UpdatedAtUtc
        );
        var versions = template
            .Versions.OrderByDescending(v => v.VersionNumber)
            .Select(EmailTemplateMapper.ToVersionResponse)
            .ToList();
        return Result.Success(new SystemTemplateDetail(SystemTemplateMapping.ToSummary(row, keyPolicy), versions));
    }
}

public static class ListSystemLayoutsHandler
{
    public static Task<IReadOnlyList<SystemLayoutSummary>> Handle(
        ListSystemLayoutsQuery _,
        IScribePlatformReader reader,
        CancellationToken ct
    ) => reader.ListSystemLayoutsAsync(ct);
}

public static class GetSystemHeaderLogoHandler
{
    public static async Task<SystemHeaderLogoResponse> Handle(
        GetSystemHeaderLogoQuery _,
        ISystemAssetRefRepository assets,
        CancellationToken ct
    )
    {
        var logo = await assets.GetByKeyAsync(SystemAssetKeys.HeaderLogo, ct);
        return logo is null
            ? new SystemHeaderLogoResponse(false, null, null, null)
            : new SystemHeaderLogoResponse(true, logo.ContentType, logo.SizeBytes, logo.UpdatedAtUtc);
    }
}

public static class GetSenderPolicyMatrixHandler
{
    public static async Task<IReadOnlyList<SenderPolicyRow>> Handle(
        GetSenderPolicyMatrixQuery _,
        IScribePlatformReader reader,
        TemplateKeyPolicy keyPolicy,
        CancellationToken ct
    ) =>
        (await reader.ListSystemTemplatesAsync(ct))
            .Select(r => SystemTemplateMapping.ToSummary(r, keyPolicy))
            .OrderBy(r => r.TemplateKey, StringComparer.Ordinal)
            .ThenBy(r => r.Channel, StringComparer.Ordinal)
            .Select(r => new SenderPolicyRow(
                r.TemplateKey,
                r.Channel,
                r.SenderPolicy,
                r.Overridable,
                r.DispatchScopeOverride
            ))
            .ToList();
}

public static class ListTenantTemplatesHandler
{
    public static async Task<PagedResult<TenantTemplateMetadata>> Handle(
        ListTenantTemplatesQuery query,
        IScribePlatformReader reader,
        CancellationToken ct
    )
    {
        var (page, size) = ScribePlatformPaging.Normalize(query.Page, query.PageSize);
        var rows = await reader.ListTenantTemplatesAsync(query.TenantId, page, size, ct);
        // Proyección explícita: el nombre que puso la oficina tampoco sale.
        var items = rows
            .Items.Select(r => new TenantTemplateMetadata(
                r.Id,
                r.TemplateKey,
                r.Channel,
                r.Status,
                r.VersionCount,
                r.PublishedVersionNumber,
                r.LatestVersionStatus,
                r.PublishedAtUtc,
                r.CreatedAtUtc,
                r.UpdatedAtUtc
            ))
            .ToList();
        return new PagedResult<TenantTemplateMetadata>(items, rows.Page, rows.Size, rows.TotalCount);
    }
}
