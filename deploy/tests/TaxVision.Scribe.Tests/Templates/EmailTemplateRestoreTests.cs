using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;

namespace TaxVision.Scribe.Tests.Templates;

/// <summary>
/// SCR-PD (INV-8): restaurar nunca reactiva una versión. Crea un borrador nuevo con el contenido de una versión
/// archivada y el número siguiente; la archivada queda intacta.
/// </summary>
public sealed class EmailTemplateRestoreTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Restore_creates_a_new_draft_and_leaves_the_archived_version_untouched()
    {
        var (template, first, _) = TwoPublishedVersions();

        var restored = template.StartDraftFrom(first.Id, Now).Value;

        Assert.Equal(EmailVersionStatus.Draft, restored.Status);
        Assert.Equal(first.Subject, restored.Subject);
        Assert.Equal(first.HtmlFileId, restored.HtmlFileId);
        Assert.Equal(first.LayoutId, restored.LayoutId);
        Assert.Equal(EmailVersionStatus.Archived, first.Status);
        Assert.Equal(["name"], restored.VariableDefinitions.Select(v => v.Name));
    }

    [Fact]
    public void Restored_draft_gets_the_next_number()
    {
        var (template, first, second) = TwoPublishedVersions();

        var restored = template.StartDraftFrom(first.Id, Now).Value;

        Assert.Equal(second.VersionNumber + 1, restored.VersionNumber);
    }

    [Fact]
    public void Only_an_archived_version_can_be_restored()
    {
        var (template, _, published) = TwoPublishedVersions();

        var result = template.StartDraftFrom(published.Id, Now);

        Assert.Equal("EmailTemplateVersion.NotArchived", result.Error.Code);
    }

    internal static (
        EmailTemplate Template,
        EmailTemplateVersion First,
        EmailTemplateVersion Second
    ) TwoPublishedVersions(
        TemplateScope scope = TemplateScope.System,
        Guid? tenantId = null,
        string key = "custom.platform_notice"
    )
    {
        var template = EmailTemplate
            .CreateNew(scope, tenantId, TemplateKey.Create(key).Value, "Notice", null, Guid.NewGuid(), Now)
            .Value;
        var layoutId = Guid.NewGuid();
        var first = Add(template, "First subject", layoutId);
        template.PublishVersion(first.Id, Guid.NewGuid(), Now);
        var second = Add(template, "Second subject", layoutId);
        template.PublishVersion(second.Id, Guid.NewGuid(), Now.AddMinutes(1));
        return (template, first, second);
    }

    private static EmailTemplateVersion Add(EmailTemplate template, string subject, Guid layoutId) =>
        template
            .AddDraftVersion(
                subject,
                $"system/templates/x/{Guid.NewGuid():N}.html",
                Guid.NewGuid(),
                null,
                null,
                null,
                null,
                null,
                null,
                layoutId,
                1,
                [("name", VariableType.String, false, null, null)],
                Now
            )
            .Value;
}
