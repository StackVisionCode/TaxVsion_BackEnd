using BuildingBlocks.Infrastructure.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Infrastructure.Persistence;

namespace TaxVision.Scribe.Infrastructure.Startup;

/// <summary>
/// SCR-SEC-01 (03 §7.4): al arrancar cuenta las filas de oficina que el render ya no aplica (plantillas con clave
/// no sustituible y mappings de oficina). Solo escribe los números; no borra ni muestra contenido.
/// </summary>
public sealed class IgnoredOfficeRowsReporter(
    IServiceScopeFactory scopeFactory,
    IHostApplicationLifetime lifetime,
    ILogger<IgnoredOfficeRowsReporter> logger
) : DeferredStartupHostedService(lifetime, logger)
{
    protected override async Task ExecuteAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ScribeDbContext>();
        var keyPolicy = scope.ServiceProvider.GetRequiredService<TemplateKeyPolicy>();

        // Filtro global fuera a propósito: el conteo es de toda la plataforma.
        var officeKeys = await db
            .EmailTemplates.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.Scope == TemplateScope.Tenant)
            .Select(t => t.TemplateKey)
            .ToListAsync(cancellationToken);
        var ignoredTemplates = officeKeys.Count(key => !keyPolicy.CanTenantOverride(key));
        var ignoredMappings = await db
            .EventTemplateMappings.IgnoreQueryFilters()
            .CountAsync(m => m.Scope == TemplateScope.Tenant, cancellationToken);

        logger.Log(
            ignoredTemplates + ignoredMappings > 0 ? LogLevel.Warning : LogLevel.Information,
            "Scribe protected keys: {IgnoredTemplates} office template rows and {IgnoredMappings} office event mappings are ignored at render.",
            ignoredTemplates,
            ignoredMappings
        );
    }
}
