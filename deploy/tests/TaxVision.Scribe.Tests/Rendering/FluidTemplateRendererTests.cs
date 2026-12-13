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

public sealed class FluidTemplateRendererTests
{
    private static readonly EventKey TestEventKey = EventKey.Create("auth.password_reset_requested.v1").Value;
    private static readonly TemplateKey TestTemplateKey = TemplateKey.Create("auth.password_reset").Value;
    private static readonly LayoutKey TestLayoutKey = LayoutKey.Create("system-base").Value;

    private readonly Guid _htmlFileId = Guid.NewGuid();
    private readonly Guid _textFileId = Guid.NewGuid();
    private readonly Guid _layoutHtmlFileId = Guid.NewGuid();

    private readonly EmailTemplate _template;
    private readonly EmailLayout _layout;
    private readonly FakeCloudStorageClient _cloudStorage = new();
    private readonly FakeTemplateSourceCache _l2Cache = new();

    public FluidTemplateRendererTests()
    {
        _template = EmailTemplate
            .CreateNew(
                TemplateScope.System,
                null,
                TestTemplateKey,
                "Password reset",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        _layout = EmailLayout
            .CreateNew(TemplateScope.System, null, TestLayoutKey, "System base", null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;

        var layoutVersion = _layout
            .AddDraftVersion(
                "system/layouts/system-base/v1/layout.html",
                _layoutHtmlFileId,
                null,
                null,
                null,
                null,
                DateTime.UtcNow
            )
            .Value;
        _layout.PublishVersion(layoutVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        var templateVersion = _template
            .AddDraftVersion(
                "Reset your password, {{ name }}",
                "system/templates/auth.password_reset/v1/template.html",
                _htmlFileId,
                "system/templates/auth.password_reset/v1/template.txt",
                _textFileId,
                null,
                null,
                null,
                null,
                _layout.Id,
                layoutVersion.VersionNumber,
                [],
                DateTime.UtcNow
            )
            .Value;
        _template.PublishVersion(templateVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        _cloudStorage.Seed(_htmlFileId, "<p>Hi {{ name }}, click {{ link }}.</p>");
        _cloudStorage.Seed(_textFileId, "Hi {{ name }}, click {{ link }}.");
        _cloudStorage.Seed(
            _layoutHtmlFileId,
            "<html><body>{{ body | raw }}<footer>{{ current_year }}</footer></body></html>"
        );
    }

    private static readonly LogoAsset SystemLogo = new(Guid.NewGuid(), "image/png", 1024, IsFallback: false);

    private FluidTemplateRenderer BuildRenderer(
        IMemoryCache l1Cache,
        BuildingBlocks.TenantTimeZones.ITenantTimeZoneResolver? zones = null,
        ScribeRenderingOptions? rendering = null,
        BuildingBlocks.Platform.IPlatformSettings? platform = null
    ) =>
        new(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(_template),
            new FakeEmailLayoutRepository(_layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(_template),
                new FakeEmailLayoutRepository(_layout)
            ),
            _cloudStorage,
            new FakeLogoResolver(SystemLogo),
            new FakeTenantProfileRefRepository(),
            platform ?? TestPlatform.Settings,
            l1Cache,
            _l2Cache,
            NullLogger<FluidTemplateRenderer>.Instance,
            zones,
            rendering is null ? null : Microsoft.Extensions.Options.Options.Create(rendering)
        );

    // Tope de tamaño (03 §11): un render que se pasa falla con código estable y no deja nada cacheado de más.
    [Fact]
    public async Task Output_over_the_limit_fails_without_caching()
    {
        var l1 = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var renderer = BuildRenderer(l1, rendering: new ScribeRenderingOptions { MaxOutputBytes = 64 });
        var request = new RenderRequest(
            TestEventKey,
            TenantId: null,
            Locale: null,
            Variables: new Dictionary<string, object?> { ["name"] = new string('a', 500), ["link"] = "https://x" }
        );

        var first = await renderer.RenderAsync(request);
        var second = await renderer.RenderAsync(request);

        Assert.True(first.IsFailure);
        Assert.Equal("EmailRenderer.OutputTooLarge", first.Error.Code);
        Assert.True(second.IsFailure);
        Assert.Equal("EmailRenderer.OutputTooLarge", second.Error.Code);
    }

    [Fact]
    public async Task Source_over_the_limit_fails_without_caching()
    {
        _cloudStorage.Seed(_htmlFileId, "<p>" + new string('x', 4096) + "</p>");
        var l1 = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var renderer = BuildRenderer(l1, rendering: new ScribeRenderingOptions { MaxSourceBytes = 1024 });

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsFailure);
        Assert.Equal("EmailRenderer.SourceTooLarge", result.Error.Code);
        Assert.Equal(0, _l2Cache.SetCalls);
        Assert.Equal(0, l1.Count);
    }

    // El motor no tiene proveedor de archivos: include y render no leen nada del disco.
    [Theory]
    [InlineData("{% include 'appsettings.json' %}")]
    [InlineData("{% render '../../../appsettings.json' %}")]
    public async Task Include_and_render_tags_cannot_read_files(string tag)
    {
        _cloudStorage.Seed(_htmlFileId, "<p>start</p>" + tag + "<p>end</p>");
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        if (result.IsSuccess)
        {
            Assert.DoesNotContain("ConnectionStrings", result.Value.Html, StringComparison.Ordinal);
            Assert.DoesNotContain("Logging", result.Value.Html, StringComparison.Ordinal);
        }
    }

    private static RenderRequest BuildRequest() =>
        new(
            TestEventKey,
            TenantId: null,
            Locale: null,
            Variables: new Dictionary<string, object?> { ["name"] = "Ana", ["link"] = "https://x" }
        );

    [Fact]
    public async Task RenderAsync_imposes_the_platform_brand_over_whatever_the_caller_sends()
    {
        _cloudStorage.Seed(
            _layoutHtmlFileId,
            "<html><body>{{ body | raw }}<footer>{{ product_name }} | {{ platform_legal_name }} | "
                + "{{ platform_website }} | {{ platform_support_email }}</footer></body></html>"
        );
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));
        var request = new RenderRequest(
            TestEventKey,
            TenantId: null,
            Locale: null,
            Variables: new Dictionary<string, object?>
            {
                ["name"] = "Ana",
                ["link"] = "https://x",
                ["product_name"] = "OldBrand",
            }
        );

        var result = await renderer.RenderAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Contains("TaxOffix | TaxOffix LLC | https://taxoffix.io | support@taxoffix.io", result.Value.Html);
        Assert.DoesNotContain("OldBrand", result.Value.Html);
    }

    [Fact]
    public async Task RenderAsync_gives_the_layout_the_privacy_link_and_the_platform_address()
    {
        _cloudStorage.Seed(
            _layoutHtmlFileId,
            "<html><body>{{ body | raw }}<footer>{{ platform_privacy_url }} | {{ platform_address }}</footer></body></html>"
        );
        var renderer = BuildRenderer(
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            platform: TestPlatform.With(new("1 Main St", "Suite 2", "Miami", "FL", "33101", "US"))
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.Contains("https://www.taxoffix.io/privacy | 1 Main St, Suite 2, Miami, FL 33101, US", result.Value.Html);
    }

    // SCR-10: sin esto no se puede saber qué contenido llevó un correo ya enviado.
    [Fact]
    public async Task RenderAsync_reports_the_template_and_layout_versions_it_used()
    {
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.Equal(TestTemplateKey.Value, result.Value.TemplateKey);
        Assert.Equal(1, result.Value.VersionNumber);
        Assert.Equal(1, result.Value.LayoutVersionNumber);
    }

    [Fact]
    public async Task RenderAsync_parses_and_renders_variables_into_subject_html_and_text()
    {
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.Equal("Reset your password, Ana", result.Value.Subject);
        Assert.Contains("Hi Ana, click https://x.", result.Value.Html);
        Assert.Equal("Hi Ana, click https://x.", result.Value.Text);
    }

    [Fact]
    public async Task RenderAsync_text_fallback_strips_head_style_and_mso_comment_so_no_css_leaks()
    {
        // Template SIN archivo de texto → fuerza el fallback HtmlToText(finalHtml). El layout trae head con
        // <title>/<style> y el comentario condicional MSO (<o:PixelsPerInch>96</o:PixelsPerInch>): nada de eso
        // es texto visible, y sin limpiarlo se cuela como cuerpo de texto plano (lo que Gmail mostraba en la
        // notificación).
        var htmlFileId = Guid.NewGuid();
        var layoutHtmlFileId = Guid.NewGuid();

        var template = EmailTemplate
            .CreateNew(
                TemplateScope.System,
                null,
                TestTemplateKey,
                "Password reset",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layout = EmailLayout
            .CreateNew(TemplateScope.System, null, TestLayoutKey, "System base", null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;

        var layoutVersion = layout
            .AddDraftVersion(
                "system/layouts/system-base/v1/layout.html",
                layoutHtmlFileId,
                null,
                null,
                null,
                null,
                DateTime.UtcNow
            )
            .Value;
        layout.PublishVersion(layoutVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        var templateVersion = template
            .AddDraftVersion(
                "Reset your password, {{ name }}",
                "system/templates/auth.password_reset/v1/template.html",
                htmlFileId,
                null, // text path
                null, // text file id → dispara el fallback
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
        template.PublishVersion(templateVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        var cloudStorage = new FakeCloudStorageClient();
        cloudStorage.Seed(htmlFileId, "<p>Hi {{ name }}, click {{ link }}.</p>");
        cloudStorage.Seed(
            layoutHtmlFileId,
            "<!DOCTYPE html><html><head><title>TaxProffice</title>"
                + "<!--[if mso]><xml><o:PixelsPerInch>96</o:PixelsPerInch></xml>"
                + "<style type=\"text/css\">body, table { font-family: Arial !important; }</style><![endif]-->"
                + "<style type=\"text/css\">html, body { margin:0 !important; } table { border-collapse:collapse; }</style>"
                + "</head><body>"
                + "<div style=\"display:none;\">{{ subject }}</div>"
                + "{{ body | raw }}</body></html>"
        );

        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(template),
                new FakeEmailLayoutRepository(layout)
            ),
            cloudStorage,
            new FakeLogoResolver(SystemLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        var text = result.Value.Text!;
        Assert.DoesNotContain("border-collapse", text);
        Assert.DoesNotContain("font-family", text);
        Assert.DoesNotContain("PixelsPerInch", text);
        Assert.DoesNotContain("<style", text);
        Assert.Contains("Hi Ana, click https://x.", text);
    }

    [Fact]
    public async Task RenderAsync_injects_template_preheader_default_into_the_layout_hidden_div()
    {
        const string preheader = "Reset your password with the secure link inside.";
        var renderer = BuildRendererWithPreheaderLayout(preheaderVariableDefault: preheader, out _);

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.Contains(preheader, result.Value.Html);
        // El div oculto va arriba del cuerpo, así que la preview es lo primero del texto plano derivado.
        Assert.StartsWith(preheader, result.Value.Text);
    }

    [Theory]
    [InlineData("Es", "Tu oficina necesita información.")]
    [InlineData("En", "Your office needs information.")]
    public async Task RenderAsync_renders_a_bilingual_preheader_default_with_the_send_language(
        string language,
        string expected
    )
    {
        var renderer = BuildRendererWithPreheaderLayout(
            "{% if language == 'Es' %}Tu oficina necesita información.{% else %}Your office needs information.{% endif %}",
            out _
        );

        var result = await renderer.RenderAsync(
            new RenderRequest(
                TestEventKey,
                TenantId: null,
                Locale: null,
                Variables: new Dictionary<string, object?>
                {
                    ["name"] = "Ana",
                    ["link"] = "https://x",
                    ["language"] = language,
                }
            )
        );

        Assert.True(result.IsSuccess);
        Assert.StartsWith(expected, result.Value.Text);
    }

    [Fact]
    public async Task RenderAsync_falls_back_to_subject_when_the_template_has_no_preheader()
    {
        var renderer = BuildRendererWithPreheaderLayout(preheaderVariableDefault: null, out _);

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        // Sin variable 'preheader' declarada, el div oculto cae al subject.
        Assert.StartsWith("Reset your password, Ana", result.Value.Text);
    }

    // Renderer con un template SIN texto propio y un layout cuyo div oculto imprime {{ preheader }}. Si
    // preheaderVariableDefault no es null se declara la variable 'preheader' con ese default.
    private FluidTemplateRenderer BuildRendererWithPreheaderLayout(
        string? preheaderVariableDefault,
        out EmailTemplate template
    )
    {
        var htmlFileId = Guid.NewGuid();
        var layoutHtmlFileId = Guid.NewGuid();

        template = EmailTemplate
            .CreateNew(
                TemplateScope.System,
                null,
                TestTemplateKey,
                "Password reset",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layout = EmailLayout
            .CreateNew(TemplateScope.System, null, TestLayoutKey, "System base", null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;

        var layoutVersion = layout
            .AddDraftVersion(
                "system/layouts/system-base/v1/layout.html",
                layoutHtmlFileId,
                null,
                null,
                null,
                null,
                DateTime.UtcNow
            )
            .Value;
        layout.PublishVersion(layoutVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        IReadOnlyList<(string, VariableType, bool, string?, string?)> variables = preheaderVariableDefault is null
            ? []
            : [("preheader", VariableType.String, false, preheaderVariableDefault, null)];

        var templateVersion = template
            .AddDraftVersion(
                "Reset your password, {{ name }}",
                "system/templates/auth.password_reset/v1/template.html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                layout.Id,
                layoutVersion.VersionNumber,
                variables,
                DateTime.UtcNow
            )
            .Value;
        template.PublishVersion(templateVersion.Id, Guid.NewGuid(), DateTime.UtcNow);

        var cloudStorage = new FakeCloudStorageClient();
        cloudStorage.Seed(htmlFileId, "<p>Hi {{ name }}, click {{ link }}.</p>");
        cloudStorage.Seed(
            layoutHtmlFileId,
            "<html><body><div style=\"display:none;\">{{ preheader }}</div>{{ body | raw }}</body></html>"
        );

        return new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(template),
                new FakeEmailLayoutRepository(layout)
            ),
            cloudStorage,
            new FakeLogoResolver(SystemLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance
        );
    }

    [Fact]
    public async Task RenderAsync_wraps_the_rendered_body_inside_the_layout_placeholder()
    {
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.StartsWith("<html><body><p>Hi Ana", result.Value.Html);
        Assert.EndsWith($"<footer>{DateTime.UtcNow.Year}</footer></body></html>", result.Value.Html);
    }

    [Fact]
    public async Task RenderAsync_does_not_double_escape_the_body_html_and_still_escapes_other_layout_variables()
    {
        _cloudStorage.Seed(_layoutHtmlFileId, "<html><body>{{ body | raw }}<p>{{ tenant_name }}</p></body></html>");
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));
        var request = new RenderRequest(
            TestEventKey,
            TenantId: null,
            Locale: null,
            Variables: new Dictionary<string, object?>
            {
                ["name"] = "Ana",
                ["link"] = "https://x",
                ["tenant_name"] = "Acme & Co",
            }
        );

        var result = await renderer.RenderAsync(request);

        Assert.True(result.IsSuccess);
        Assert.Contains("<p>Hi Ana, click https://x.</p>", result.Value.Html);
        Assert.Contains("Acme &amp; Co", result.Value.Html);
    }

    [Fact]
    public async Task RenderAsync_fails_when_layout_html_has_no_body_placeholder()
    {
        _cloudStorage.Seed(_layoutHtmlFileId, "<html><body>no placeholder here</body></html>");
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsFailure);
        Assert.Equal("EmailLayout.Body", result.Error.Code);
    }

    [Fact]
    public async Task RenderAsync_uses_l1_cache_on_a_second_call_without_hitting_cloud_storage_again()
    {
        var l1Cache = new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 });
        var renderer = BuildRenderer(l1Cache);

        var first = await renderer.RenderAsync(BuildRequest());
        Assert.True(first.IsSuccess);
        var downloadsAfterFirstCall = _cloudStorage.DownloadCount;
        Assert.True(downloadsAfterFirstCall > 0);

        var second = await renderer.RenderAsync(BuildRequest());

        Assert.True(second.IsSuccess);
        Assert.Equal(downloadsAfterFirstCall, _cloudStorage.DownloadCount);
    }

    [Fact]
    public async Task RenderAsync_uses_l2_cache_when_l1_is_empty_avoiding_a_new_cloud_storage_download()
    {
        var firstRenderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));
        var first = await firstRenderer.RenderAsync(BuildRequest());
        Assert.True(first.IsSuccess);
        var downloadsAfterFirstCall = _cloudStorage.DownloadCount;
        Assert.True(_l2Cache.SetCalls > 0);

        // Nuevo L1 (vacío) pero mismo L2 (ya poblado por la llamada anterior) y mismo CloudStorage.
        var secondRenderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));
        var second = await secondRenderer.RenderAsync(BuildRequest());

        Assert.True(second.IsSuccess);
        Assert.Equal(downloadsAfterFirstCall, _cloudStorage.DownloadCount);
    }

    [Fact]
    public async Task RenderAsync_downloads_from_cloud_storage_on_a_full_cache_miss_and_populates_l2()
    {
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        // 3 artefactos distintos en CloudStorage: html del template, text del template, html del layout.
        Assert.Equal(3, _cloudStorage.DownloadCount);
        Assert.Equal(3, _l2Cache.SetCalls);
    }

    [Fact]
    public async Task RenderAsync_fails_when_no_event_mapping_exists()
    {
        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(templateKey: null)),
            new FakeEmailTemplateRepository(_template),
            new FakeEmailLayoutRepository(_layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(_template),
                new FakeEmailLayoutRepository(_layout)
            ),
            _cloudStorage,
            new FakeLogoResolver(SystemLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            _l2Cache,
            NullLogger<FluidTemplateRenderer>.Instance
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsFailure);
        Assert.Equal("EmailRenderer.NoMapping", result.Error.Code);
    }

    [Fact]
    public async Task RenderAsync_populates_inline_assets_with_the_resolved_logo()
    {
        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(_template),
            new FakeEmailLayoutRepository(_layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(_template),
                new FakeEmailLayoutRepository(_layout)
            ),
            _cloudStorage,
            new FakeLogoResolver(SystemLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            _l2Cache,
            NullLogger<FluidTemplateRenderer>.Instance
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        var asset = Assert.Single(result.Value.InlineAssets);
        Assert.Equal("logo-header", asset.ContentId);
        Assert.Equal(SystemLogo.CloudStorageFileId, asset.CloudStorageFileId);
    }

    [Fact]
    public async Task RenderAsync_shows_the_missing_logo_banner_when_the_layout_gates_it_and_logo_falls_back()
    {
        _cloudStorage.Seed(
            _layoutHtmlFileId,
            "<html><body>{% if tenant_logo_missing %}<b>Configura tu logo</b>{% endif %}{{ body | raw }}</body></html>"
        );
        var fallbackLogo = new LogoAsset(Guid.NewGuid(), "image/png", 512, IsFallback: true);
        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(_template),
            new FakeEmailLayoutRepository(_layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(_template),
                new FakeEmailLayoutRepository(_layout)
            ),
            _cloudStorage,
            new FakeLogoResolver(fallbackLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            _l2Cache,
            NullLogger<FluidTemplateRenderer>.Instance
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.Contains("Configura tu logo", result.Value.Html);
    }

    [Fact]
    public async Task RenderAsync_hides_the_missing_logo_banner_when_the_tenant_has_its_own_logo()
    {
        _cloudStorage.Seed(
            _layoutHtmlFileId,
            "<html><body>{% if tenant_logo_missing %}<b>Configura tu logo</b>{% endif %}{{ body | raw }}</body></html>"
        );
        var ownLogo = new LogoAsset(Guid.NewGuid(), "image/png", 512, IsFallback: false);
        var renderer = new FluidTemplateRenderer(
            new EventTemplateResolver(new FakeEventTemplateMappingRepository(TestTemplateKey)),
            new FakeEmailTemplateRepository(_template),
            new FakeEmailLayoutRepository(_layout),
            new FakePublishedTemplateReader(
                new FakeEmailTemplateRepository(_template),
                new FakeEmailLayoutRepository(_layout)
            ),
            _cloudStorage,
            new FakeLogoResolver(ownLogo),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            _l2Cache,
            NullLogger<FluidTemplateRenderer>.Instance
        );

        var result = await renderer.RenderAsync(BuildRequest());

        Assert.True(result.IsSuccess);
        Assert.DoesNotContain("Configura tu logo", result.Value.Html);
    }

    private sealed class FakeEventTemplateMappingRepository(TemplateKey? templateKey) : IEventTemplateMappingRepository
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
        )
        {
            if (templateKey is null)
                return Task.FromResult<IReadOnlyList<EventTemplateMapping>>([]);

            var mapping = EventTemplateMapping
                .CreateNew(TemplateScope.System, null, TestEventKey, templateKey, null, priority: 0, DateTime.UtcNow)
                .Value;
            return Task.FromResult<IReadOnlyList<EventTemplateMapping>>([mapping]);
        }

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    }

    // ---------- Fechas tipadas (P18): se imprimen en la zona de quien lee, sin tocar la plantilla ----------

    /// <summary>
    /// Aceptación de la Fase 5: toda plantilla sembrada que declara fechas, renderizada con instantes tipados para una
    /// oficina en Nueva York y otra en Tokio, sale sin marcador, sin ISO crudo y sin "UTC" escrito.
    /// </summary>
    [Theory]
    [MemberData(nameof(SeedsWithDates))]
    public async Task Every_seeded_template_with_dates_prints_them_readably_in_new_york_and_tokyo(
        string templateKey,
        string zone
    )
    {
        var seed = TaxVision.Scribe.Application.Templates.Seed.NotificationTemplateSeedSource.All.Single(s =>
            s.TemplateKey == templateKey
        );
        _cloudStorage.Seed(_htmlFileId, seed.Html);
        _cloudStorage.Seed(_textFileId, seed.Subject);
        var variables = seed.Variables.ToDictionary(
            v => v.Name,
            v =>
                v.Type switch
                {
                    // Fecha pasada: office_deadline cuenta desde la hora real y, a menos de una hora, imprime
                    // solo "in N minutes"; en el pasado siempre imprime la fecha completa.
                    VariableType.Date => Marker("$instant", "2025-11-18T14:00:00Z"),
                    // false: las ramas "es el último intento" o "vencido" esconden la fecha.
                    VariableType.Bool => (object?)false,
                    VariableType.Number => 3,
                    VariableType.Url => "https://office.example.com/x",
                    _ => "Sample",
                }
        );
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }));

        var result = await renderer.RenderAsync(
            new RenderRequest(TestEventKey, null, null, variables, TimeZoneId: zone)
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        foreach (var output in new[] { result.Value.Html, result.Value.Text ?? string.Empty })
        {
            Assert.DoesNotContain("$instant", output);
            Assert.DoesNotContain("2025-11-18T14", output);
            Assert.DoesNotContain(" UTC", output);
        }
        // Lo que sí se imprime: 14:00Z del 18 es el 18 en Nueva York (9:00) y en Tokio (23:00).
        // task.form_request_returned.v1 declara due_date pero no la imprime (así estaba antes de la Fase 5).
        if (templateKey != "task.form_request_returned.v1")
            Assert.Contains("Nov 18", result.Value.Html + result.Value.Text);
    }

    public static IEnumerable<object[]> SeedsWithDates() =>
        TaxVision
            .Scribe.Application.Templates.Seed.NotificationTemplateSeedSource.All.Where(s =>
                !string.IsNullOrWhiteSpace(s.Html) && s.Variables.Any(v => v.Type == VariableType.Date)
            )
            .SelectMany(s =>
                new[]
                {
                    new object[] { s.TemplateKey, "America/New_York" },
                    new object[] { s.TemplateKey, "Asia/Tokyo" },
                }
            );

    private static object Marker(string kind, string value) =>
        System.Text.Json.JsonDocument.Parse($"{{\"{kind}\":\"{value}\"}}").RootElement.Clone();

    private async Task<string?> RenderTextAsync(
        string text,
        object? when,
        string? zone = null,
        Guid? tenantId = null,
        string? locale = null,
        BuildingBlocks.TenantTimeZones.ITenantTimeZoneResolver? zones = null
    )
    {
        _cloudStorage.Seed(_textFileId, text);
        var renderer = BuildRenderer(new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }), zones);
        var result = await renderer.RenderAsync(
            new RenderRequest(
                TestEventKey,
                tenantId,
                locale is null ? null : TaxVision.Scribe.Domain.ValueObjects.Locale.Create(locale).Value,
                new Dictionary<string, object?>
                {
                    ["name"] = "Ana",
                    ["link"] = "https://x",
                    ["when"] = when,
                },
                TimeZoneId: zone
            )
        );
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : "");
        return result.Value.Text;
    }

    [Theory]
    [InlineData("America/New_York", "Wed, Nov 18, 2026, 9:00 AM · New York time, GMT-5")]
    [InlineData("Asia/Tokyo", "Wed, Nov 18, 2026, 11:00 PM · Tokyo time, GMT+9")]
    public async Task A_typed_instant_prints_in_the_reader_time_zone(string zone, string expected)
    {
        Assert.Equal(expected, await RenderTextAsync("{{ when }}", Marker("$instant", "2026-11-18T14:00:00Z"), zone));
    }

    [Fact]
    public async Task A_typed_civil_date_prints_as_is_whatever_the_zone()
    {
        Assert.Equal("Nov 15, 2026", await RenderTextAsync("{{ when }}", Marker("$date", "2026-11-15"), "Asia/Tokyo"));
    }

    [Fact]
    public async Task The_office_filters_give_the_date_or_the_time_alone()
    {
        Assert.Equal(
            "Nov 18, 2026 / 9:00 AM",
            await RenderTextAsync(
                "{{ when | office_date }} / {{ when | office_time }}",
                Marker("$instant", "2026-11-18T14:00:00Z"),
                "America/New_York"
            )
        );
    }

    /// <summary>Las plantillas de cobros preguntan por "" o blank: una fecha tipada cuenta como presente.</summary>
    [Fact]
    public async Task A_typed_date_counts_as_present_in_template_conditions()
    {
        Assert.Equal(
            "yes|yes",
            await RenderTextAsync(
                "{% if when != \"\" %}yes{% endif %}|{% if when != blank %}yes{% endif %}",
                Marker("$instant", "2026-11-18T14:00:00Z"),
                "America/New_York"
            )
        );
    }

    /// <summary>Tolerante: un emisor viejo que manda texto sigue saliendo igual.</summary>
    [Fact]
    public async Task A_date_sent_as_text_prints_unchanged()
    {
        Assert.Equal(
            "Nov 18, 2026 at 9 AM",
            await RenderTextAsync("{{ when }}", "Nov 18, 2026 at 9 AM", "America/New_York")
        );
    }

    [Fact]
    public async Task Without_a_zone_the_instant_is_labelled_utc()
    {
        Assert.Equal(
            "Wed, Nov 18, 2026, 2:00 PM · UTC",
            await RenderTextAsync("{{ when }}", Marker("$instant", "2026-11-18T14:00:00Z"))
        );
    }

    [Fact]
    public async Task Without_a_requested_zone_the_office_zone_is_used()
    {
        var text = await RenderTextAsync(
            "{{ when }}",
            Marker("$instant", "2026-11-18T14:00:00Z"),
            tenantId: Guid.NewGuid(),
            zones: new FixedZones("America/Chicago")
        );

        Assert.Equal("Wed, Nov 18, 2026, 8:00 AM · Chicago time, GMT-6", text);
    }

    [Fact]
    public async Task The_language_of_the_send_picks_the_format()
    {
        Assert.Equal(
            "18 de noviembre de 2026, 9:00 · hora de New York, GMT-5",
            await RenderTextAsync(
                "{{ when }}",
                Marker("$instant", "2026-11-18T14:00:00Z"),
                "America/New_York",
                locale: "es"
            )
        );
    }

    private sealed class FixedZones(string timeZoneId) : BuildingBlocks.TenantTimeZones.ITenantTimeZoneResolver
    {
        public Task<BuildingBlocks.TimeZones.ResolvedTimeZone> ResolveAsync(
            Guid tenantId,
            CancellationToken ct = default
        ) => Task.FromResult(BuildingBlocks.TimeZones.ResolvedTimeZone.Resolve(timeZoneId));

        public void Forget(Guid tenantId) { }
    }
}
