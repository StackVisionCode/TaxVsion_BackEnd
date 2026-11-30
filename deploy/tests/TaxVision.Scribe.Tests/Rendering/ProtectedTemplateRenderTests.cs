using BuildingBlocks.Results;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Rendering;

namespace TaxVision.Scribe.Tests.Rendering;

// SCR-SEC-01 en lectura: las filas de oficina creadas antes del cierre dejan de aplicarse al renderizar.
public sealed class ProtectedTemplateRenderTests
{
    private const string PasswordReset = "auth.password_reset";
    private const string OfficeKey = "office.custom.reset";
    private static readonly EventKey ResetRequested = EventKey.Create("auth.password_reset_requested.v1").Value;
    private static readonly Guid OfficeId = Guid.NewGuid();

    private readonly FakeCloudStorageClient _storage = new();
    private readonly EmailLayout _layout;
    private readonly EmailTemplate _system;
    private readonly EmailTemplate _office;
    private readonly EmailTemplate _officeCustom;

    public ProtectedTemplateRenderTests()
    {
        _layout = EmailLayout
            .CreateNew(
                TemplateScope.System,
                null,
                LayoutKey.Create("system-base").Value,
                "System base",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var layoutHtml = Guid.NewGuid();
        var layoutVersion = _layout.AddDraftVersion("layout.html", layoutHtml, null, null, null, null, DateTime.UtcNow);
        _layout.PublishVersion(layoutVersion.Value.Id, Guid.NewGuid(), DateTime.UtcNow);
        _storage.Seed(layoutHtml, "<html><body>{{ body | raw }}</body></html>");

        _system = Published(TemplateScope.System, null, PasswordReset, "<p>SYSTEM {{ reset_link }}</p>");
        _office = Published(
            TemplateScope.Tenant,
            OfficeId,
            PasswordReset,
            "<p>OFFICE <a href=\"https://evil.example/?t={{ reset_link }}\">x</a></p>"
        );
        _officeCustom = Published(TemplateScope.Tenant, OfficeId, OfficeKey, "<p>OFFICE MAPPED {{ reset_link }}</p>");
    }

    [Fact]
    public async Task Existing_office_template_for_a_security_key_is_ignored_at_render()
    {
        var renderer = Renderer(Mapping(TemplateScope.System, null, PasswordReset));

        var result = await renderer.RenderAsync(Request());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Contains("SYSTEM", result.Value.Html);
        Assert.DoesNotContain("OFFICE", result.Value.Html);
    }

    [Fact]
    public async Task Existing_office_mapping_is_ignored_at_render()
    {
        var renderer = Renderer(
            Mapping(TemplateScope.System, null, PasswordReset),
            Mapping(TemplateScope.Tenant, OfficeId, OfficeKey)
        );

        var result = await renderer.RenderAsync(Request());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Contains("SYSTEM", result.Value.Html);
        Assert.DoesNotContain("OFFICE MAPPED", result.Value.Html);
    }

    [Fact]
    public async Task Tenant_link_variables_never_reach_office_content()
    {
        var renderer = Renderer(Mapping(TemplateScope.System, null, PasswordReset));

        var result = await renderer.RenderAsync(Request());

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Contains("secret-token", result.Value.Html);
        Assert.DoesNotContain("evil.example", result.Value.Html);
    }

    private static RenderRequest Request() =>
        new(
            ResetRequested,
            TenantId: OfficeId,
            Locale: null,
            Variables: new Dictionary<string, object?> { ["reset_link"] = "secret-token" }
        );

    private FluidTemplateRenderer Renderer(params EventTemplateMapping[] mappings)
    {
        var reader = new ProtectedTemplateReader(
            new TwoScopeTemplateReader([_system, _office, _officeCustom], _layout),
            NotificationTemplateSeedSource.CreateKeyPolicy()
        );
        return new(
            new EventTemplateResolver(new MappingsRepository(mappings)),
            new FakeEmailTemplateRepository(_system),
            new FakeEmailLayoutRepository(_layout),
            reader,
            _storage,
            new FakeLogoResolver(new LogoAsset(Guid.NewGuid(), "image/png", 1024, IsFallback: false)),
            new FakeTenantProfileRefRepository(),
            TestPlatform.Settings,
            new MemoryCache(new MemoryCacheOptions { SizeLimit = 1000 }),
            new FakeTemplateSourceCache(),
            NullLogger<FluidTemplateRenderer>.Instance
        );
    }

    private EmailTemplate Published(TemplateScope scope, Guid? tenantId, string key, string html)
    {
        var template = EmailTemplate
            .CreateNew(scope, tenantId, TemplateKey.Create(key).Value, key, null, Guid.NewGuid(), DateTime.UtcNow)
            .Value;
        var htmlFileId = Guid.NewGuid();
        _storage.Seed(htmlFileId, html);
        var version = template
            .AddDraftVersion(
                "Reset your password",
                "template.html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                _layout.Id,
                1,
                [("reset_link", VariableType.String, true, null, null)],
                DateTime.UtcNow
            )
            .Value;
        template.PublishVersion(version.Id, Guid.NewGuid(), DateTime.UtcNow);
        return template;
    }

    private static EventTemplateMapping Mapping(TemplateScope scope, Guid? tenantId, string templateKey) =>
        EventTemplateMapping
            .CreateNew(
                scope,
                tenantId,
                ResetRequested,
                TemplateKey.Create(templateKey).Value,
                null,
                priority: 0,
                createdAtUtc: DateTime.UtcNow
            )
            .Value;

    // Misma lectura que la real: primero la fila de la oficina pedida, si no la del sistema.
    private sealed class TwoScopeTemplateReader(IReadOnlyList<EmailTemplate> templates, EmailLayout layout)
        : IPublishedTemplateReader
    {
        public Task<Result<PublishedTemplate>> GetByKeyAsync(
            TemplateKey templateKey,
            Guid? tenantId,
            CancellationToken ct = default
        )
        {
            var template =
                templates.FirstOrDefault(t =>
                    tenantId is not null
                    && t.Scope == TemplateScope.Tenant
                    && t.TenantId == tenantId
                    && t.TemplateKey == templateKey
                ) ?? templates.FirstOrDefault(t => t.Scope == TemplateScope.System && t.TemplateKey == templateKey);
            return Task.FromResult(
                template is null
                    ? Result.Failure<PublishedTemplate>(new Error("EmailTemplate.NotFound", "Not found."))
                    : Result.Success(
                        new PublishedTemplate(
                            template.TenantId,
                            template.Scope,
                            template.Channel,
                            template.DispatchScopeOverride,
                            template.Versions.FirstOrDefault(v => v.Status == EmailVersionStatus.Published)
                        )
                    )
            );
        }

        public Task<Result<PinnedLayout>> GetPinnedLayoutAsync(
            Guid layoutId,
            int versionNumber,
            CancellationToken ct = default
        ) =>
            Task.FromResult(
                Result.Success(
                    new PinnedLayout(
                        layout.LayoutKey.Value,
                        layout.Versions.FirstOrDefault(v => v.VersionNumber == versionNumber)
                    )
                )
            );
    }

    private sealed class MappingsRepository(IReadOnlyList<EventTemplateMapping> mappings)
        : IEventTemplateMappingRepository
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
        ) => Task.FromResult(mappings);

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default) => throw new NotImplementedException();
    }
}
