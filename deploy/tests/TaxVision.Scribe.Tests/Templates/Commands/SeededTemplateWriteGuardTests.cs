using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates.Validation;

namespace TaxVision.Scribe.Tests.Templates.Commands;

/// <summary>
/// SCR-PD (SCR-011): una plantilla de sistema que el código siembra no se edita por la API, ni siquiera un
/// PlatformAdmin: el seeder la pisaría en el siguiente arranque. El seeder sigue republicando por huella.
/// </summary>
public sealed class SeededTemplateWriteGuardTests
{
    [Fact]
    public async Task Seeded_key_cannot_be_published_through_the_api()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions(key: "auth.password_reset");

        var result = await PublishEmailTemplateVersionHandler.Handle(
            new PublishEmailTemplateVersionCommand(template.Id, first.Id, null, true, Guid.NewGuid()),
            new FakeEmailTemplateRepository(template),
            new FakeTemplateStorageService(),
            new EmailHtmlSafetyValidator(),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            CancellationToken.None
        );

        Assert.Equal("EmailTemplate.ManagedByCode", result.Error.Code);
    }

    [Fact]
    public void A_key_outside_the_seeded_catalog_is_not_managed_by_code()
    {
        var policy = NotificationTemplateSeedSource.CreateKeyPolicy();

        Assert.Null(
            TaxVision.Scribe.Application.Templates.TemplateErrors.ManagedByCode(
                TaxVision.Scribe.Domain.TemplateScope.System,
                TaxVision.Scribe.Domain.ValueObjects.TemplateKey.Create("custom.platform_notice").Value,
                policy
            )
        );
    }
}
