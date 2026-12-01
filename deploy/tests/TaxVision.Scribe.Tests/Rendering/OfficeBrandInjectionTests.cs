using BuildingBlocks.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates.BaseLayouts;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Rendering;

namespace TaxVision.Scribe.Tests.Rendering;

/// <summary>
/// SCR-PB: la marca de correo de la oficina llega a <c>tenant-base</c> como datos, nunca como marcado. Colores
/// validados, textos escapados, bloques del pie según los interruptores y, sin marca, el mismo correo de siempre.
/// </summary>
public sealed class OfficeBrandInjectionTests
{
    private static readonly EventKey EventKeyValue = EventKey.Create("billing.invoice_sent.v1").Value;
    private static readonly TemplateKey TemplateKeyValue = TemplateKey.Create("billing.invoice_sent").Value;
    private static readonly LogoAsset Logo = new(Guid.NewGuid(), "image/png", 512, IsFallback: false);

    [Fact]
    public async Task Brand_values_are_html_encoded()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, signatureLine: "<script>alert(1)</script>", footerNote: "a & b");

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("a &amp; b", html);
    }

    [Fact]
    public async Task Invalid_stored_color_falls_back_to_the_default()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, primaryColor: "red;background:url(https://evil.example/x)");

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.DoesNotContain("evil.example", html);
        Assert.Contains("#083645", html);
    }

    [Fact]
    public async Task A_valid_color_reaches_the_layout()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, primaryColor: "#1E466B");

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.Contains("#1E466B", html);
    }

    [Fact]
    public async Task The_primary_color_paints_the_template_buttons()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, primaryColor: "#7C3AED");
        const string button = """<a href="#" style="background-color:#1E466B;border:1px solid #1E466B;">Pay</a>""";

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands, button);

        Assert.Contains("background-color:#7C3AED;border:1px solid #7C3AED;", html);
        Assert.DoesNotContain("#1E466B", html);
    }

    [Fact]
    public async Task Without_a_color_the_buttons_keep_the_platform_blue()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, signatureLine: "The team");
        const string button = """<a href="#" style="background-color:#1E466B;">Pay</a>""";

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands, button);

        Assert.Contains("background-color:#1E466B;", html);
    }

    [Fact]
    public async Task Footer_blocks_follow_the_switches()
    {
        var (tenantId, profiles, brands) = Office();
        profiles.Contacts[tenantId] = ("(305) 555-0100", "hello@manfer.example", "https://manfer.example", null);
        brands.Seed(tenantId, showPhone: true, showEmail: false, showWebsite: true, showAddress: false);

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.Contains("(305) 555-0100", html);
        Assert.Contains("https://manfer.example", html);
        Assert.DoesNotContain("hello@manfer.example", html);
        Assert.DoesNotContain("1600 Main St", html);
    }

    [Fact]
    public async Task Missing_contact_value_hides_its_block()
    {
        var (tenantId, profiles, brands) = Office();
        brands.Seed(tenantId, showPhone: true);

        var html = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.DoesNotContain("brand-phone", html);
    }

    [Fact]
    public async Task Without_a_brand_the_output_equals_the_current_layout()
    {
        var (tenantId, profiles, brands) = Office();

        var current = await RenderAsync(BaseLayoutHtml.TenantBaseV1, tenantId, profiles, brands);
        var next = await RenderAsync(BaseLayoutHtml.TenantBaseV2, tenantId, profiles, brands);

        Assert.Equal(current, next);
    }

    private static (
        Guid TenantId,
        FakeTenantProfileRefRepository Profiles,
        FakeTenantEmailBrandRefRepository Brands
    ) Office()
    {
        var tenantId = Guid.NewGuid();
        var profiles = new FakeTenantProfileRefRepository();
        profiles.Names[tenantId] = "Manfer Tax Office";
        profiles.Profiles[tenantId] = (null, "1600 Main St, Miami, FL 33101");
        return (tenantId, profiles, new FakeTenantEmailBrandRefRepository());
    }

    private static async Task<string> RenderAsync(
        string layoutHtml,
        Guid tenantId,
        FakeTenantProfileRefRepository profiles,
        FakeTenantEmailBrandRefRepository brands,
        string body = "<p>Hello.</p>"
    )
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
                LayoutKey.Create("tenant-base").Value,
                "tenant-base",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layoutVersion = layout
            .AddDraftVersion(
                "system/layouts/tenant-base/v1.html",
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
                [],
                DateTime.UtcNow
            )
            .Value;
        template.PublishVersion(version.Id, Guid.NewGuid(), DateTime.UtcNow);

        var cloudStorage = new FakeCloudStorageClient();
        cloudStorage.Seed(htmlFileId, body);
        cloudStorage.Seed(layoutHtmlFileId, layoutHtml);

        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new OneMapping()),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(template),
                new FakeEmailLayoutRepository(layout)
            ),
            cloudStorage,
            new FakeLogoResolver(Logo),
            profiles,
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance,
            emailBrands: brands
        );
        var result = await renderer.RenderAsync(
            new RenderRequest(EventKeyValue, tenantId, Locale: null, new Dictionary<string, object?>())
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        // El año cambia el pie: se compara sin él.
        return result.Value.Html;
    }

    private sealed class OneMapping : IEventTemplateMappingRepository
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
