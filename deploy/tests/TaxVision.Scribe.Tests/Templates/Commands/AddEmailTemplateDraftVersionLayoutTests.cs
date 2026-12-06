using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates.Validation;

namespace TaxVision.Scribe.Tests.Templates.Commands;

// SCR-SEC-02: el layout de una versión es de sistema o de la misma oficina; el rechazo no dice cómo se llama.
public sealed class AddEmailTemplateDraftVersionLayoutTests
{
    private const string OverridableKey = "office.custom.note";
    private const string ForeignLayoutKey = "office-b-secret-layout";
    private static readonly Guid OfficeA = Guid.NewGuid();
    private static readonly Guid OfficeB = Guid.NewGuid();

    // Solo para estas pruebas: una clave sustituible, para llegar a la comprobación del layout.
    private static readonly TemplateKeyPolicy Policy = new([
        new TemplateKeyDefinition(OverridableKey, Overridable: true, ["name"]),
    ]);

    [Fact]
    public async Task Layout_of_another_office_is_rejected_without_leaking_its_key()
    {
        var template = OfficeTemplate();
        var foreignLayout = Layout(TemplateScope.Tenant, OfficeB, ForeignLayoutKey);
        var unitOfWork = new FakeUnitOfWork();

        var result = await AddDraftAsync(template, foreignLayout, unitOfWork);

        Assert.True(result.IsFailure);
        Assert.Equal("EmailLayout.Forbidden", result.Error.Code);
        Assert.DoesNotContain(ForeignLayoutKey, result.Error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(template.Versions);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task System_layout_and_own_office_layout_are_accepted()
    {
        var withSystem = await AddDraftAsync(
            OfficeTemplate(),
            Layout(TemplateScope.System, null, "system-base"),
            new FakeUnitOfWork()
        );
        var withOwn = await AddDraftAsync(
            OfficeTemplate(),
            Layout(TemplateScope.Tenant, OfficeA, "office-a-layout"),
            new FakeUnitOfWork()
        );

        Assert.True(withSystem.IsSuccess);
        Assert.True(withOwn.IsSuccess);
    }

    private static Task<BuildingBlocks.Results.Result<EmailTemplateVersionResponse>> AddDraftAsync(
        EmailTemplate template,
        EmailLayout layout,
        FakeUnitOfWork unitOfWork
    ) =>
        AddEmailTemplateDraftVersionHandler.Handle(
            new AddEmailTemplateDraftVersionCommand(
                template.Id,
                OfficeA,
                false,
                "Hello",
                "<p>{{ name }}</p>",
                null,
                null,
                layout.Id,
                1,
                [new VariableDefinitionInput("name", VariableType.String, true, null, null)],
                Guid.NewGuid()
            ),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakeTemplateStorageService(),
            Policy,
            unitOfWork,
            new FakeMessageBus(),
            default
        );

    private static EmailTemplate OfficeTemplate() =>
        EmailTemplate
            .CreateNew(
                TemplateScope.Tenant,
                OfficeA,
                TemplateKey.Create(OverridableKey).Value,
                "Office note",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;

    private static EmailLayout Layout(TemplateScope scope, Guid? tenantId, string layoutKey) =>
        EmailLayout
            .CreateNew(
                scope,
                tenantId,
                LayoutKey.Create(layoutKey).Value,
                "Layout",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
}
