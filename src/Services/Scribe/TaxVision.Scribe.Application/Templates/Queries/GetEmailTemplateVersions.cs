using BuildingBlocks.Results;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;

namespace TaxVision.Scribe.Application.Templates.Queries;

/// <summary><c>GET /scribe/templates/{id}/versions</c>: historial de versiones (la publicada primero).</summary>
public sealed record GetEmailTemplateVersionsQuery(Guid TemplateId, Guid? TenantId, bool IsPlatformAdmin);

/// <param name="ManagedByCode">La siembra el código: sin «Restore» ni «Publish» (SCR-011).</param>
public sealed record EmailTemplateVersionHistory(
    bool ManagedByCode,
    IReadOnlyList<EmailTemplateVersionResponse> Versions
);

public static class GetEmailTemplateVersionsHandler
{
    public static async Task<Result<EmailTemplateVersionHistory>> Handle(
        GetEmailTemplateVersionsQuery query,
        IEmailTemplateRepository templates,
        TemplateKeyPolicy keyPolicy,
        CancellationToken ct
    )
    {
        var templateResult = await templates.GetByIdAsync(query.TemplateId, ct);
        if (templateResult.IsFailure)
            return Result.Failure<EmailTemplateVersionHistory>(templateResult.Error);

        var template = templateResult.Value;
        // Una oficina ve las suyas y las de sistema; nunca las de otra oficina (sin revelar que existen).
        // DV2-05: el operador tampoco ve las de una oficina.
        if (template.Scope == TemplateScope.Tenant && (query.IsPlatformAdmin || template.TenantId != query.TenantId))
            return Result.Failure<EmailTemplateVersionHistory>(
                new Error("EmailTemplate.NotFound", "The template was not found.")
            );

        var versions = template
            .Versions.OrderByDescending(v => v.Status == EmailVersionStatus.Published)
            .ThenByDescending(v => v.VersionNumber)
            .Select(EmailTemplateMapper.ToVersionResponse)
            .ToList();
        var managedByCode = TemplateErrors.ManagedByCode(template.Scope, template.TemplateKey, keyPolicy) is not null;
        return Result.Success(new EmailTemplateVersionHistory(managedByCode, versions));
    }
}
