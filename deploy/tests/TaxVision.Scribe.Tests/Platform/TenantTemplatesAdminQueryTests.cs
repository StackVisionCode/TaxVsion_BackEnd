using System.Reflection;
using BuildingBlocks.Authorization;
using BuildingBlocks.Tenancy;
using BuildingBlocks.Web.ActorTypeAuthorization;
using Microsoft.EntityFrameworkCore;
using TaxVision.Scribe.Api.Controllers;
using TaxVision.Scribe.Application.Abstractions;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Infrastructure.Persistence;
using TaxVision.Scribe.Infrastructure.Platform;

namespace TaxVision.Scribe.Tests.Platform;

/// <summary>
/// V2-F8-L13: Scribe en lectura para plataforma. Las plantillas de una oficina salen como metadatos, sin cuerpo; las
/// de sistema con su política de remitente y si las gestiona el código.
/// </summary>
public sealed class TenantTemplatesAdminQueryTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
    private const string CodeKey = "auth.welcome";

    [Fact]
    public async Task Has_no_body()
    {
        await using var db = Database();
        var office = Guid.NewGuid();
        var published = Template(TemplateScope.Tenant, office, "billing.invoice_sent");
        var version = published
            .AddDraftVersion(
                "Your invoice from Acme",
                "html/key",
                Guid.NewGuid(),
                null,
                null,
                null,
                null,
                null,
                null,
                Guid.NewGuid(),
                1,
                [],
                Now
            )
            .Value;
        published.PublishVersion(version.Id, Guid.NewGuid(), Now);
        db.EmailTemplates.AddRange(
            published,
            Template(TemplateScope.Tenant, office, "billing.receipt"),
            Template(TemplateScope.Tenant, Guid.NewGuid(), "billing.invoice_sent"),
            Template(TemplateScope.System, null, CodeKey)
        );
        await db.SaveChangesAsync();

        var result = await ListTenantTemplatesHandler.Handle(
            new ListTenantTemplatesQuery(office),
            new ScribePlatformReader(db),
            default
        );

        Assert.Equal(2, result.TotalCount);
        var row = result.Items.Single(r => r.TemplateKey == "billing.invoice_sent");
        Assert.Equal((1, 1, "Published"), (row.VersionCount, row.PublishedVersionNumber, row.LatestVersionStatus));
        // Sin asunto, cuerpo, nombre, descripción ni variables: solo clave, canal, estados y fechas.
        string[] forbidden =
        [
            "subject",
            "html",
            "text",
            "body",
            "content",
            "name",
            "description",
            "variable",
            "design",
        ];
        Assert.All(
            typeof(TenantTemplateMetadata).GetProperties(),
            p => Assert.DoesNotContain(forbidden, f => p.Name.Contains(f, StringComparison.OrdinalIgnoreCase))
        );
    }

    [Fact]
    public async Task Office_templates_cap_page_size_and_return_total()
    {
        await using var db = Database();
        var office = Guid.NewGuid();
        for (var i = 0; i < 130; i++)
            db.EmailTemplates.Add(Template(TemplateScope.Tenant, office, $"custom.key_{i:000}"));
        await db.SaveChangesAsync();

        var result = await ListTenantTemplatesHandler.Handle(
            new ListTenantTemplatesQuery(office, Page: 1, PageSize: 500),
            new ScribePlatformReader(db),
            default
        );

        Assert.Equal(100, result.Items.Count);
        Assert.Equal(130, result.TotalCount);
    }

    [Fact]
    public async Task System_templates_exclude_office_templates_and_flag_managed_by_code()
    {
        await using var db = Database();
        db.EmailTemplates.AddRange(
            Template(TemplateScope.System, null, CodeKey),
            Template(TemplateScope.System, null, "custom.platform_note"),
            Template(TemplateScope.Tenant, Guid.NewGuid(), CodeKey)
        );
        await db.SaveChangesAsync();

        var result = await ListSystemTemplatesHandler.Handle(
            new ListSystemTemplatesQuery(),
            new ScribePlatformReader(db),
            KeyPolicy(),
            default
        );

        Assert.Equal(2, result.TotalCount);
        var code = result.Items.Single(r => r.TemplateKey == CodeKey);
        Assert.True(code.ManagedByCode);
        Assert.Equal("SystemOnly", code.SenderPolicy);
        Assert.False(result.Items.Single(r => r.TemplateKey == "custom.platform_note").ManagedByCode);
    }

    [Fact]
    public async Task Office_template_detail_is_not_served_as_system()
    {
        await using var db = Database();
        var office = Template(TemplateScope.Tenant, Guid.NewGuid(), CodeKey);
        db.EmailTemplates.Add(office);
        await db.SaveChangesAsync();

        var result = await GetSystemTemplateHandler.Handle(
            new GetSystemTemplateQuery(office.Id),
            new ScribePlatformReader(db),
            KeyPolicy(),
            default
        );

        Assert.Equal("EmailTemplate.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Sender_policy_matrix_lists_system_keys()
    {
        await using var db = Database();
        db.EmailTemplates.AddRange(
            Template(TemplateScope.System, null, CodeKey),
            Template(TemplateScope.Tenant, Guid.NewGuid(), "billing.receipt")
        );
        await db.SaveChangesAsync();

        var matrix = await GetSenderPolicyMatrixHandler.Handle(
            new GetSenderPolicyMatrixQuery(),
            new ScribePlatformReader(db),
            KeyPolicy(),
            default
        );

        var row = Assert.Single(matrix);
        Assert.Equal(
            (CodeKey, "Email", "SystemOnly", false),
            (row.TemplateKey, row.Channel, row.SenderPolicy, row.Overridable)
        );
    }

    [Fact]
    public async Task System_layouts_exclude_office_layouts()
    {
        await using var db = Database();
        db.EmailLayouts.AddRange(
            Layout(TemplateScope.System, null, "base"),
            Layout(TemplateScope.Tenant, Guid.NewGuid(), "office")
        );
        await db.SaveChangesAsync();

        var layouts = await ListSystemLayoutsHandler.Handle(
            new ListSystemLayoutsQuery(),
            new ScribePlatformReader(db),
            default
        );

        Assert.Equal("base", Assert.Single(layouts).LayoutKey);
    }

    [Fact]
    public async Task Header_logo_reports_metadata()
    {
        var logo = await GetSystemHeaderLogoHandler.Handle(
            new GetSystemHeaderLogoQuery(),
            new OneAsset(SystemAssetRef.Create(SystemAssetKeys.HeaderLogo, Guid.NewGuid(), "image/png", 2048, Now)),
            default
        );
        var missing = await GetSystemHeaderLogoHandler.Handle(
            new GetSystemHeaderLogoQuery(),
            new OneAsset(null),
            default
        );

        Assert.Equal(
            (true, "image/png", 2048L, (DateTime?)Now),
            (logo.Configured, logo.ContentType, logo.SizeBytes, logo.UpdatedAtUtc)
        );
        Assert.False(missing.Configured);
    }

    [Theory]
    [InlineData(nameof(ScribePlatformAdminController.SystemTemplates))]
    [InlineData(nameof(ScribePlatformAdminController.SystemTemplate))]
    [InlineData(nameof(ScribePlatformAdminController.SystemLayouts))]
    [InlineData(nameof(ScribePlatformAdminController.HeaderLogo))]
    [InlineData(nameof(ScribePlatformAdminController.SenderPolicies))]
    public void Platform_reads_require_config_read(string action) =>
        Assert.Equal([PlatformPermissions.ConfigRead], Permissions(typeof(ScribePlatformAdminController), action));

    [Fact]
    public void Office_templates_require_content_metadata_read() =>
        Assert.Equal(
            [PlatformPermissions.ContentMetadataRead],
            Permissions(typeof(ScribePlatformAdminController), nameof(ScribePlatformAdminController.TenantTemplates))
        );

    [Theory]
    [InlineData(typeof(EmailTemplatesController), nameof(EmailTemplatesController.SetDispatchScope))]
    [InlineData(typeof(SystemAssetsController), nameof(SystemAssetsController.UpdateHeaderLogo))]
    public void Platform_only_writes_require_templates_manage(Type controller, string action) =>
        Assert.Equal([PlatformPermissions.TemplatesManage], Permissions(controller, action));

    // Escrituras compartidas: la oficina sigue con su permiso; el operador necesita además el de plataforma.
    [Theory]
    [InlineData(typeof(EmailTemplatesController), nameof(EmailTemplatesController.Create))]
    [InlineData(typeof(EmailTemplatesController), nameof(EmailTemplatesController.AddDraftVersion))]
    [InlineData(typeof(EmailTemplatesController), nameof(EmailTemplatesController.PublishVersion))]
    [InlineData(typeof(EmailTemplatesController), nameof(EmailTemplatesController.Restore))]
    [InlineData(typeof(EmailLayoutsController), nameof(EmailLayoutsController.Create))]
    [InlineData(typeof(EmailLayoutsController), nameof(EmailLayoutsController.AddDraftVersion))]
    [InlineData(typeof(EmailLayoutsController), nameof(EmailLayoutsController.PublishVersion))]
    public void Shared_writes_require_templates_manage_for_operators(Type controller, string action)
    {
        var forOperator = controller
            .GetMethod(action)!
            .GetCustomAttributes<HasPermissionForActorAttribute>()
            .Single(a => a.ActorType == BuildingBlocks.ActorTypeAuthorization.ActorType.PlatformAdmin);
        Assert.Equal(PlatformPermissions.TemplatesManage, forOperator.Permission);
    }

    private static string[] Permissions(Type controller, string action) =>
        controller
            .GetCustomAttributes<HasPermissionAttribute>(inherit: true)
            .Concat(controller.GetMethod(action)!.GetCustomAttributes<HasPermissionAttribute>(inherit: true))
            .Select(a => a.Policy![HasPermissionAttribute.PolicyPrefix.Length..])
            .ToArray();

    private static TemplateKeyPolicy KeyPolicy() =>
        new([new TemplateKeyDefinition(CodeKey, false, [], SenderPolicy.SystemOnly)]);

    private static EmailTemplate Template(TemplateScope scope, Guid? tenant, string key) =>
        EmailTemplate
            .CreateNew(
                scope,
                tenant,
                TemplateKey.Create(key).Value,
                "Acme welcome",
                "For Acme clients",
                Guid.NewGuid(),
                Now
            )
            .Value;

    private static EmailLayout Layout(TemplateScope scope, Guid? tenant, string key) =>
        EmailLayout.CreateNew(scope, tenant, LayoutKey.Create(key).Value, key, null, Guid.NewGuid(), Now).Value;

    private static ScribeDbContext Database() =>
        new(
            new DbContextOptionsBuilder<ScribeDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }

    private sealed class OneAsset(SystemAssetRef? asset) : ISystemAssetRefRepository
    {
        public Task<SystemAssetRef?> GetByKeyAsync(string key, CancellationToken ct = default) =>
            Task.FromResult(key == SystemAssetKeys.HeaderLogo ? asset : null);

        public Task AddAsync(SystemAssetRef assetRef, CancellationToken ct = default) => Task.CompletedTask;

        public void Remove(SystemAssetRef assetRef) { }
    }
}
