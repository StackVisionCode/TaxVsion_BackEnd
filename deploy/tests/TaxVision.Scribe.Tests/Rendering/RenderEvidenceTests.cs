using BuildingBlocks.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Rendering;

namespace TaxVision.Scribe.Tests.Rendering;

/// <summary>
/// SCR-PD (SCR-010): el render devuelve las variables declaradas y no sensibles (evidencia), acotadas, y la versión
/// de la marca usada. Con versiones inmutables, eso reconstruye el contenido sin guardar el HTML ni los enlaces.
/// </summary>
public sealed class RenderEvidenceTests
{
    private static readonly EventKey EventKeyValue = EventKey.Create("billing.invoice_sent.v1").Value;
    private static readonly TemplateKey TemplateKeyValue = TemplateKey.Create("billing.invoice_sent").Value;

    [Fact]
    public async Task Evidence_keeps_declared_plain_variables_and_drops_links_and_codes()
    {
        var result = await RenderAsync(
            new Dictionary<string, object?>
            {
                ["invoice_number"] = "INV-7",
                ["payment_link"] = "https://pay.example/t/secret-token",
                ["code"] = "123456",
                ["undeclared"] = "x",
            }
        );

        var evidence = result.Value.EvidenceVariables!;
        Assert.Equal("INV-7", evidence["invoice_number"]);
        Assert.False(evidence.ContainsKey("payment_link"));
        Assert.False(evidence.ContainsKey("code"));
        Assert.False(evidence.ContainsKey("undeclared"));
    }

    [Fact]
    public async Task Evidence_values_are_capped()
    {
        var result = await RenderAsync(new Dictionary<string, object?> { ["invoice_number"] = new string('9', 5000) });

        Assert.True(result.Value.EvidenceVariables!["invoice_number"].Length <= 200);
    }

    private static async Task<Result<RenderedContent>> RenderAsync(IReadOnlyDictionary<string, object?> variables)
    {
        var htmlFileId = Guid.NewGuid();
        var layoutHtmlFileId = Guid.NewGuid();
        var template = EmailTemplate
            .CreateNew(TemplateScope.System, null, TemplateKeyValue, "Invoice", null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;
        var layout = EmailLayout
            .CreateNew(
                TemplateScope.System,
                null,
                LayoutKey.Create("system-base").Value,
                "system-base",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layoutVersion = layout
            .AddDraftVersion(
                "system/layouts/system-base/v1.html",
                layoutHtmlFileId,
                null,
                null,
                null,
                null,
                DateTime.UtcNow
            )
            .Value;
        layout.PublishVersion(layoutVersion.Id, Guid.NewGuid(), DateTime.UtcNow);
        var version = template
            .AddDraftVersion(
                "Invoice",
                "system/templates/billing.invoice_sent/v1.html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                layout.Id,
                layoutVersion.VersionNumber,
                [
                    ("invoice_number", VariableType.String, false, null, null),
                    ("payment_link", VariableType.Url, false, null, null),
                    ("code", VariableType.String, false, null, null),
                ],
                DateTime.UtcNow
            )
            .Value;
        template.PublishVersion(version.Id, Guid.NewGuid(), DateTime.UtcNow);

        var storage = new FakeCloudStorageClient();
        storage.Seed(htmlFileId, "<p>{{ invoice_number }}</p>");
        storage.Seed(layoutHtmlFileId, "<html><body>{{ body | raw }}</body></html>");
        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new Mapping()),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(template),
                new FakeEmailLayoutRepository(layout)
            ),
            storage,
            new FakeLogoResolver(new LogoAsset(Guid.NewGuid(), "image/png", 10, IsFallback: false)),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance
        );
        var result = await renderer.RenderAsync(new RenderRequest(EventKeyValue, Guid.NewGuid(), null, variables));
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result;
    }

    private sealed class Mapping : IEventTemplateMappingRepository
    {
        public Task AddAsync(EventTemplateMapping mapping, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<Result<EventTemplateMapping>> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<EventTemplateMapping>> ListAsync(Guid? tenantId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<EventTemplateMapping>> GetEnabledForEventAsync(
            EventKey eventKey,
            Guid? tenantId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<EventTemplateMapping>>([
                EventTemplateMapping
                    .CreateNew(TemplateScope.System, null, EventKeyValue, TemplateKeyValue, null, 0, DateTime.UtcNow)
                    .Value,
            ]);

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
