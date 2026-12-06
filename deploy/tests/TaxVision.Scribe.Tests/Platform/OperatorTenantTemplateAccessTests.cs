using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Layouts.Commands;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Queries;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates;
using TaxVision.Scribe.Tests.Templates.Validation;

namespace TaxVision.Scribe.Tests.Platform;

/// <summary>
/// DV2-05: por las rutas legacy un operador nunca lee ni toca el cuerpo de una plantilla o un layout de una oficina
/// (responde como si no existiera). Las de sistema las sigue manejando; la oficina ve las suyas.
/// </summary>
public sealed class OperatorTenantTemplateAccessTests
{
    private static readonly Guid OfficeId = Guid.NewGuid();

    [Fact]
    public async Task Operator_cannot_read_the_versions_of_an_office_template()
    {
        var (template, _, _) = EmailTemplateRestoreTests.TwoPublishedVersions(TemplateScope.Tenant, OfficeId);

        var result = await VersionsAsync(template, tenantId: null, isPlatformAdmin: true);

        Assert.Equal("EmailTemplate.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Operator_cannot_preview_an_office_template()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(TemplateScope.Tenant, OfficeId);

        var result = await PreviewTemplateHandler.Handle(
            new PreviewTemplateVersionQuery(first.Id, new Dictionary<string, object?>(), null, true),
            new FakeEmailTemplateRepository(template),
            null!,
            CancellationToken.None
        );

        Assert.Equal("EmailTemplateVersion.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Operator_cannot_validate_an_office_template()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(TemplateScope.Tenant, OfficeId);

        var result = await ValidateTemplateHandler.Handle(
            new ValidateTemplateVersionQuery(first.Id, null, true),
            new FakeEmailTemplateRepository(template),
            new FakeTemplateStorageService(),
            new EmailHtmlSafetyValidator(),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            CancellationToken.None
        );

        Assert.Equal("EmailTemplateVersion.NotFound", result.Error.Code);
    }

    [Fact]
    public async Task Operator_cannot_restore_an_office_template()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(TemplateScope.Tenant, OfficeId);

        var result = await RestoreEmailTemplateVersionHandler.Handle(
            new RestoreEmailTemplateVersionCommand(template.Id, first.Id, null, true),
            new FakeEmailTemplateRepository(template),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.Equal("EmailTemplate.Forbidden", result.Error.Code);
    }

    [Fact]
    public async Task Operator_cannot_publish_an_office_layout()
    {
        var layout = EmailLayout
            .CreateNew(
                TemplateScope.Tenant,
                OfficeId,
                LayoutKey.Create("office-base").Value,
                "Office base",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        var storage = new FakeTemplateStorageService();
        var htmlFileId = Guid.NewGuid();
        storage.Seed(htmlFileId, "<html><body>{{ body | raw }}</body></html>");
        var version = layout.AddDraftVersion("layout.html", htmlFileId, null, null, null, null, DateTime.UtcNow).Value;

        var result = await PublishEmailLayoutVersionHandler.Handle(
            new PublishEmailLayoutVersionCommand(layout.Id, version.Id, null, true, Guid.NewGuid()),
            new FakeEmailLayoutRepository(layout),
            storage,
            new EmailHtmlSafetyValidator(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("EmailLayout.Forbidden", result.Error.Code);
        Assert.Equal(EmailVersionStatus.Draft, version.Status);
    }

    [Fact]
    public async Task Operator_still_reads_system_template_versions()
    {
        var (template, _, _) = EmailTemplateRestoreTests.TwoPublishedVersions();

        var result = await VersionsAsync(template, tenantId: null, isPlatformAdmin: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Versions.Count);
    }

    [Fact]
    public async Task Office_still_reads_its_own_template_versions()
    {
        var (template, _, _) = EmailTemplateRestoreTests.TwoPublishedVersions(TemplateScope.Tenant, OfficeId);

        var result = await VersionsAsync(template, OfficeId, isPlatformAdmin: false);

        Assert.True(result.IsSuccess);
    }

    private static Task<Result<EmailTemplateVersionHistory>> VersionsAsync(
        EmailTemplate template,
        Guid? tenantId,
        bool isPlatformAdmin
    ) =>
        GetEmailTemplateVersionsHandler.Handle(
            new GetEmailTemplateVersionsQuery(template.Id, tenantId, isPlatformAdmin),
            new FakeEmailTemplateRepository(template),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            CancellationToken.None
        );
}
