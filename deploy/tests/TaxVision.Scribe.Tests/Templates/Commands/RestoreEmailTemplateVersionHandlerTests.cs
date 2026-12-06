using BuildingBlocks.Results;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Tests.Rendering;

namespace TaxVision.Scribe.Tests.Templates.Commands;

/// <summary>
/// Restaurar una versión (SCR-PD): PlatformAdmin sobre plantillas de sistema que no siembra el código; una oficina
/// nunca sobre una de sistema ni sobre una clave no sustituible; lo sembrado lo maneja el código.
/// </summary>
public sealed class RestoreEmailTemplateVersionHandlerTests
{
    [Fact]
    public async Task Platform_admin_restores_an_archived_version_of_a_non_seeded_template()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions();

        var result = await HandleAsync(template, first.Id, tenantId: null, isPlatformAdmin: true);

        Assert.True(result.IsSuccess);
        Assert.Equal(EmailVersionStatus.Draft, template.Versions.Single(v => v.Id == result.Value.Id).Status);
    }

    [Fact]
    public async Task Only_an_archived_version_can_be_restored()
    {
        var (template, _, published) = EmailTemplateRestoreTests.TwoPublishedVersions();

        var result = await HandleAsync(template, published.Id, tenantId: null, isPlatformAdmin: true);

        Assert.Equal("EmailTemplateVersion.NotArchived", result.Error.Code);
    }

    [Fact]
    public async Task Office_cannot_restore_a_system_version()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions();

        var result = await HandleAsync(template, first.Id, tenantId: Guid.NewGuid(), isPlatformAdmin: false);

        Assert.Equal("EmailTemplate.Forbidden", result.Error.Code);
    }

    [Fact]
    public async Task Office_cannot_restore_a_non_overridable_key()
    {
        var tenantId = Guid.NewGuid();
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(
            TemplateScope.Tenant,
            tenantId,
            "auth.password_reset"
        );

        var result = await HandleAsync(template, first.Id, tenantId, isPlatformAdmin: false);

        Assert.Equal("EmailTemplate.KeyNotOverridable", result.Error.Code);
    }

    [Fact]
    public async Task A_seeded_template_is_managed_by_code()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(key: "auth.password_reset");

        var result = await HandleAsync(template, first.Id, tenantId: null, isPlatformAdmin: true);

        Assert.Equal("EmailTemplate.ManagedByCode", result.Error.Code);
    }

    private static Task<Result<EmailTemplateVersionResponse>> HandleAsync(
        EmailTemplate template,
        Guid versionId,
        Guid? tenantId,
        bool isPlatformAdmin
    ) =>
        RestoreEmailTemplateVersionHandler.Handle(
            new RestoreEmailTemplateVersionCommand(template.Id, versionId, tenantId, isPlatformAdmin),
            new FakeEmailTemplateRepository(template),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            TimeProvider.System,
            CancellationToken.None
        );
}
