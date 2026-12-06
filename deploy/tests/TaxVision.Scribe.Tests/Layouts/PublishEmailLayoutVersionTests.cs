using TaxVision.Scribe.Application.Layouts.Commands;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates.Validation;

namespace TaxVision.Scribe.Tests.Layouts;

// Un layout sin {{ body }} se comería el cuerpo de todos sus correos: no se publica.
public sealed class PublishEmailLayoutVersionTests
{
    private readonly FakeTemplateStorageService _storage = new();

    [Fact]
    public async Task Layout_without_body_placeholder_is_not_published()
    {
        var (layout, version) = Draft("<html><body><p>No body here</p></body></html>");
        var unitOfWork = new FakeUnitOfWork();

        var result = await PublishAsync(layout, version, unitOfWork);

        Assert.True(result.IsFailure);
        Assert.Equal("EmailLayout.Body", result.Error.Code);
        Assert.Equal(EmailVersionStatus.Draft, version.Status);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Layout_with_body_placeholder_is_published()
    {
        var (layout, version) = Draft("<html><body>{{ body | raw }}</body></html>");

        var result = await PublishAsync(layout, version, new FakeUnitOfWork());

        Assert.True(result.IsSuccess);
        Assert.Equal(EmailVersionStatus.Published, version.Status);
    }

    private Task<BuildingBlocks.Results.Result<TaxVision.Scribe.Application.Layouts.EmailLayoutVersionResponse>> PublishAsync(
        EmailLayout layout,
        EmailLayoutVersion version,
        FakeUnitOfWork unitOfWork
    ) =>
        PublishEmailLayoutVersionHandler.Handle(
            new PublishEmailLayoutVersionCommand(layout.Id, version.Id, null, true, Guid.NewGuid()),
            new FakeEmailLayoutRepository(layout),
            _storage,
            new EmailHtmlSafetyValidator(),
            unitOfWork,
            new FakeMessageBus(),
            default
        );

    private (EmailLayout Layout, EmailLayoutVersion Version) Draft(string html)
    {
        var layout = EmailLayout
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
        var htmlFileId = Guid.NewGuid();
        _storage.Seed(htmlFileId, html);
        var version = layout.AddDraftVersion("layout.html", htmlFileId, null, null, null, null, DateTime.UtcNow).Value;
        return (layout, version);
    }
}
