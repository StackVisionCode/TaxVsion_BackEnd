using TaxVision.Scribe.Application.Layouts.Commands;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates.Validation;
using TaxVision.Scribe.Tests.TestDoubles;

namespace TaxVision.Scribe.Tests.Platform;

/// <summary>
/// V2-F8-L13: los layouts de sistema son escrituras de plataforma (<c>platform.templates.manage</c>), así que dejan
/// registro del operador. Sin contenido: ni HTML ni diseño.
/// </summary>
public sealed class EmailLayoutOperatorAuditTests
{
    private const string SecretHtml = "<html><body>{{ body | raw }} html-should-not-travel</body></html>";

    [Fact]
    public async Task Creating_a_system_layout_is_recorded()
    {
        var bus = new FakeMessageBus();

        var result = await CreateEmailLayoutHandler.Handle(
            new CreateEmailLayoutCommand(
                TemplateScope.System,
                null,
                true,
                "system-alt",
                "Alt",
                null,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailLayoutRepository(Layout()),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.LayoutCreated, record.Action);
        Assert.Equal(ScribeOperatorAudit.EmailLayoutResource, record.ResourceType);
    }

    [Fact]
    public async Task Adding_and_publishing_a_layout_version_is_recorded_without_html()
    {
        var storage = new FakeTemplateStorageService();
        var layout = Layout();
        var bus = new FakeMessageBus();

        var draft = await AddEmailLayoutDraftVersionHandler.Handle(
            new AddEmailLayoutDraftVersionCommand(
                layout.Id,
                null,
                true,
                SecretHtml,
                null,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailLayoutRepository(layout),
            storage,
            new FakeUnitOfWork(),
            bus,
            default
        );
        var published = await PublishEmailLayoutVersionHandler.Handle(
            new PublishEmailLayoutVersionCommand(
                layout.Id,
                draft.Value.Id,
                null,
                true,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailLayoutRepository(layout),
            storage,
            new EmailHtmlSafetyValidator(),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(published.IsSuccess);
        var records = bus
            .Published.OfType<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
            .ToList();
        Assert.Equal(
            [ScribeOperatorAudit.LayoutDraftAdded, ScribeOperatorAudit.LayoutVersionPublished],
            records.Select(r => r.Action)
        );
        Assert.All(
            records,
            r => Assert.DoesNotContain("html-should-not-travel", (r.BeforeJson ?? "") + (r.AfterJson ?? ""))
        );
    }

    private static EmailLayout Layout() =>
        EmailLayout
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
}
