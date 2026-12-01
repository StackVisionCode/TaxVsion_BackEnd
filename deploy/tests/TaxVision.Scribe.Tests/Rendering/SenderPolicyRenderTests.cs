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
/// El render devuelve la política declarada de la clave y el carril sale de ella, no del layout. El
/// ajuste manual de PlatformAdmin solo puede restringir.
/// </summary>
public sealed class SenderPolicyRenderTests
{
    private static readonly LogoAsset Logo = new(Guid.NewGuid(), "image/png", 512, IsFallback: false);

    private static readonly TemplateKeyPolicy Catalog = new([
        new TemplateKeyDefinition("sig.invitation.v1", false, [], SenderPolicy.SystemBranded),
        new TemplateKeyDefinition("billing.invoice_sent", false, [], SenderPolicy.OfficePreferred),
        new TemplateKeyDefinition("auth.password_reset", false, [], SenderPolicy.SystemOnly),
    ]);

    [Theory]
    [InlineData("sig.invitation.v1", "tenant-base", "SystemBranded")]
    [InlineData("billing.invoice_sent", "tenant-base", "OfficePreferred")]
    [InlineData("auth.password_reset", "system-base", "SystemOnly")]
    public async Task Render_returns_the_declared_policy(string key, string layout, string expected)
    {
        var result = await RenderAsync(key, layout);

        Assert.True(result.IsSuccess);
        Assert.Equal(expected, result.Value.SenderPolicy);
    }

    [Fact]
    public async Task Layout_alone_no_longer_decides_the_lane()
    {
        // Firma sobre tenant-base: lleva la marca de la oficina pero sale por el sistema.
        var result = await RenderAsync("sig.invitation.v1", "tenant-base");

        Assert.True(result.IsSuccess);
        Assert.Equal(DispatchScopes.System, result.Value.DispatchScope);
    }

    [Fact]
    public async Task Office_preferred_asks_for_the_office_lane()
    {
        var result = await RenderAsync("billing.invoice_sent", "tenant-base");

        Assert.Equal(DispatchScopes.TenantPreferred, result.Value.DispatchScope);
    }

    [Fact]
    public async Task A_platform_override_cannot_relax_a_system_key()
    {
        var result = await RenderAsync("auth.password_reset", "system-base", DispatchScopes.TenantPreferred);

        Assert.Equal(DispatchScopes.System, result.Value.DispatchScope);
        Assert.Equal("SystemOnly", result.Value.SenderPolicy);
    }

    [Fact]
    public async Task A_platform_override_can_restrict_an_office_preferred_key()
    {
        var result = await RenderAsync("billing.invoice_sent", "tenant-base", DispatchScopes.System);

        Assert.Equal(DispatchScopes.System, result.Value.DispatchScope);
        Assert.Equal("SystemBranded", result.Value.SenderPolicy);
    }

    private static Task<Result<RenderedContent>> RenderAsync(
        string templateKey,
        string layoutKey,
        string? dispatchOverride = null
    )
    {
        var key = TemplateKey.Create(templateKey).Value;
        var eventKey = EventKey.Create($"{templateKey}.event").Value;
        var htmlFileId = Guid.NewGuid();
        var layoutHtmlFileId = Guid.NewGuid();
        var template = EmailTemplate
            .CreateNew(TemplateScope.System, null, key, templateKey, null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;
        var layout = EmailLayout
            .CreateNew(
                TemplateScope.System,
                null,
                LayoutKey.Create(layoutKey).Value,
                layoutKey,
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layoutVersion = layout
            .AddDraftVersion(
                $"system/layouts/{layoutKey}/v1.html",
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
                "Subject",
                $"system/templates/{templateKey}/v1.html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                layout.Id,
                layoutVersion.VersionNumber,
                [],
                DateTime.UtcNow
            )
            .Value;
        template.PublishVersion(version.Id, Guid.NewGuid(), DateTime.UtcNow);
        if (dispatchOverride is not null)
            template.OverrideDispatchScope(dispatchOverride, Guid.NewGuid(), DateTime.UtcNow);

        var cloudStorage = new FakeCloudStorageClient();
        cloudStorage.Seed(htmlFileId, "<p>Hello.</p>");
        cloudStorage.Seed(layoutHtmlFileId, "<html><body>{{ body | raw }}</body></html>");

        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new SingleMapping(eventKey, key)),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(template),
                new FakeEmailLayoutRepository(layout)
            ),
            cloudStorage,
            new FakeLogoResolver(Logo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance,
            keyPolicy: Catalog
        );
        return renderer.RenderAsync(
            new RenderRequest(eventKey, Guid.NewGuid(), Locale: null, new Dictionary<string, object?>())
        );
    }

    private sealed class SingleMapping(EventKey eventKey, TemplateKey templateKey) : IEventTemplateMappingRepository
    {
        public Task AddAsync(EventTemplateMapping mapping, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<Result<EventTemplateMapping>> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<EventTemplateMapping>> ListAsync(Guid? tenantId, CancellationToken ct = default) =>
            throw new NotImplementedException();

        public Task<IReadOnlyList<EventTemplateMapping>> GetEnabledForEventAsync(
            EventKey key,
            Guid? tenantId,
            CancellationToken ct = default
        ) =>
            Task.FromResult<IReadOnlyList<EventTemplateMapping>>([
                EventTemplateMapping
                    .CreateNew(TemplateScope.System, null, eventKey, templateKey, null, priority: 0, DateTime.UtcNow)
                    .Value,
            ]);

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
