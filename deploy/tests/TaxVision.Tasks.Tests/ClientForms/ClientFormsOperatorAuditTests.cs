using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Tasks.ClientForms.Application.Common;
using TaxVision.Tasks.ClientForms.Application.Common.Abstractions;
using TaxVision.Tasks.ClientForms.Application.Library.Commands;
using TaxVision.Tasks.ClientForms.Application.Settings;
using TaxVision.Tasks.ClientForms.Application.Templates.Responses;
using TaxVision.Tasks.ClientForms.Domain.Templates;
using TaxVision.Tasks.ClientForms.Domain.ValueObjects;
using TaxVision.Tasks.ClientForms.Domain.Versions;
using TaxVision.Tasks.Infrastructure.ClientForms;
using TaxVision.Tasks.Tests.Dependencies;
using TaxVision.Tasks.Tests.TestDoubles;

namespace TaxVision.Tasks.Tests.ClientForms;

/// <summary>V2-F2-L12: la biblioteca y la disponibilidad por oficina dejan registro del operador.</summary>
public sealed class ClientFormsOperatorAuditTests
{
    private static readonly Guid UserId = Guid.Parse("40000000-0000-0000-0000-0000000000f2");
    private static readonly DateTime Now = new(2026, 10, 26, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Library_review_records_the_template_and_reviewed_version()
    {
        var (template, version) = PublishedPlatformTemplate();
        var bus = new FakeMessageBus();

        var result = await ReviewAsync(template, version, 1, bus, OperatorStamps.Operator);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ClientFormsOperatorAudit.LibraryReviewed, record.Action);
        Assert.Equal(ClientFormsOperatorAudit.LibraryTemplateResource, record.ResourceType);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Null(record.TargetTenantId);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Equal("{\"reviewedVersionNumber\":1,\"reviewerRole\":\"EA\",\"hasNote\":true}", record.AfterJson);
    }

    [Fact]
    public async Task Failed_library_review_leaves_no_record()
    {
        var (template, version) = PublishedPlatformTemplate();
        var bus = new FakeMessageBus();

        var result = await ReviewAsync(template, version, 2, bus, OperatorStamps.Operator);

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Library_review_without_stamp_has_no_record()
    {
        var (template, version) = PublishedPlatformTemplate();
        var bus = new FakeMessageBus();

        var result = await ReviewAsync(template, version, 1, bus, stamp: null);

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Library_listing_records_before_and_after()
    {
        var (template, version) = PublishedPlatformTemplate();
        var bus = new FakeMessageBus();

        var result = await ListAsync(template, version, true, bus);

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ClientFormsOperatorAudit.LibraryListed, record.Action);
        Assert.Equal(ClientFormsOperatorAudit.LibraryTemplateResource, record.ResourceType);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Equal("{\"isListed\":false,\"libraryKey\":null}", record.BeforeJson);
        Assert.Equal("{\"isListed\":true,\"libraryKey\":\"individual-tax-intake\"}", record.AfterJson);
    }

    [Fact]
    public async Task Library_unlisting_records_the_unlisted_action()
    {
        var (template, version) = PublishedPlatformTemplate();
        var bus = new FakeMessageBus();

        var result = await ListAsync(template, version, false, bus);

        Assert.True(result.IsSuccess);
        Assert.Equal(ClientFormsOperatorAudit.LibraryUnlisted, OperatorStamps.SingleAudit(bus.Published).Action);
    }

    [Fact]
    public async Task Failed_library_listing_leaves_no_record()
    {
        var template = FormTemplateHandlerTestDoubles.Template(PlatformTenant.Id);
        var bus = new FakeMessageBus();

        var result = await SetLibraryListingHandler.Handle(
            new SetLibraryListingCommand(UserId, template.Id, "individual-tax-intake", true, OperatorStamps.Operator),
            new MemoryFormTemplateRepository(template),
            new MemoryFormTemplateVersionRepository(),
            new RecordingFormAuditLog(),
            new RecordingUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Module_availability_records_the_office_and_capabilities()
    {
        var bus = new FakeMessageBus();

        var result = await SetAvailabilityAsync(
            new SetFormModuleAvailabilityCommand(
                FormTemplateHandlerTestDoubles.TenantId,
                UserId,
                "pilot",
                SignatureStepEnabled: false,
                Operator: OperatorStamps.Operator
            ),
            new AvailableBotProtection(),
            bus
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ClientFormsOperatorAudit.ModuleAvailabilityChanged, record.Action);
        Assert.Equal(ClientFormsOperatorAudit.ModuleSettingsResource, record.ResourceType);
        Assert.Equal(FormTemplateHandlerTestDoubles.TenantId.ToString(), record.ResourceId);
        Assert.Equal(FormTemplateHandlerTestDoubles.TenantId, record.TargetTenantId);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Null(record.BeforeJson);
        Assert.Contains("\"signatureStepEnabled\":false", record.AfterJson);
        Assert.Contains("\"noteChanged\":true", record.AfterJson);
        Assert.DoesNotContain("pilot", record.AfterJson);
    }

    [Fact]
    public async Task Failed_module_availability_leaves_no_record()
    {
        var bus = new FakeMessageBus();

        var result = await SetAvailabilityAsync(
            new SetFormModuleAvailabilityCommand(
                FormTemplateHandlerTestDoubles.TenantId,
                UserId,
                new string('x', 501),
                Operator: OperatorStamps.Operator
            ),
            new AvailableBotProtection(),
            bus
        );

        Assert.True(result.IsFailure);
        OperatorStamps.NoAudit(bus.Published);
    }

    private static Task<BuildingBlocks.Results.Result<FormTemplateDetailResponse>> ReviewAsync(
        FormTemplate template,
        FormTemplateVersion version,
        int reviewedVersion,
        FakeMessageBus bus,
        PlatformOperatorStamp? stamp
    ) =>
        RecordLibraryReviewHandler.Handle(
            new RecordLibraryReviewCommand(UserId, template.Id, reviewedVersion, "EA", "Looks good", stamp),
            new MemoryFormTemplateRepository(template),
            new MemoryFormTemplateVersionRepository(version),
            new RecordingFormAuditLog(),
            new RecordingUnitOfWork(),
            bus,
            default
        );

    private static Task<BuildingBlocks.Results.Result<FormTemplateDetailResponse>> ListAsync(
        FormTemplate template,
        FormTemplateVersion version,
        bool isListed,
        FakeMessageBus bus
    ) =>
        SetLibraryListingHandler.Handle(
            new SetLibraryListingCommand(
                UserId,
                template.Id,
                "individual-tax-intake",
                isListed,
                OperatorStamps.Operator
            ),
            new MemoryFormTemplateRepository(template),
            new MemoryFormTemplateVersionRepository(version),
            new RecordingFormAuditLog(),
            new RecordingUnitOfWork(),
            bus,
            default
        );

    private static Task<BuildingBlocks.Results.Result<FormModuleSettingsResponse>> SetAvailabilityAsync(
        SetFormModuleAvailabilityCommand command,
        IFormIntakeBotProtection botProtection,
        FakeMessageBus bus
    ) =>
        SetFormModuleAvailabilityHandler.Handle(
            command,
            new MemoryFormModuleSettingsRepository(),
            new RecordingFormAuditLog(),
            botProtection,
            new ClientFormsAvailabilityEvaluator(new MemoryModulesReader(["planner"])),
            new RecordingUnitOfWork(),
            bus,
            new TestCorrelationContext(),
            default
        );

    // Plantilla del tenant de plataforma con una versión publicada (LatestVersionNumber = 1).
    private static (FormTemplate Template, FormTemplateVersion Version) PublishedPlatformTemplate()
    {
        var engine = FormTemplateHandlerTestDoubles.Engine();
        var definition = engine.ParseDefinition(FormTemplateHandlerTestDoubles.ValidDefinition).Value;
        var canonical = engine.Canonicalize(definition);
        var template = FormTemplate
            .Create(
                PlatformTenant.Id,
                FormTemplateName.Create("Individual Tax Intake").Value,
                FormDescription.Create("Collect client details.").Value,
                FormDefinitionDocument.Create(canonical.Json, FormDefinitionDocument.MaxBytes).Value,
                ContentHash.Create(canonical.Sha256).Value,
                FormPurpose.ClientIntake,
                UserId,
                Now
            )
            .Value;
        var version = template.Publish(canonical, definition.Title, FormPresentation.Wizard, 1, UserId, Now).Value;
        return (template, version);
    }
}
