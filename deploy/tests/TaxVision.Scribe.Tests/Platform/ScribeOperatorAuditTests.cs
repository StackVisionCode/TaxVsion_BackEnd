using BuildingBlocks.Results;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.EventMappings.Commands;
using TaxVision.Scribe.Application.Platform;
using TaxVision.Scribe.Application.Rendering;
using TaxVision.Scribe.Application.SystemAssets.Commands;
using TaxVision.Scribe.Application.Templates;
using TaxVision.Scribe.Application.Templates.Commands;
using TaxVision.Scribe.Application.Templates.Commands.SetDispatchScope;
using TaxVision.Scribe.Application.Templates.Seed;
using TaxVision.Scribe.Application.Templates.Validation;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.Layouts;
using TaxVision.Scribe.Domain.Projections;
using TaxVision.Scribe.Domain.Templates;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;
using TaxVision.Scribe.Tests.Templates;
using TaxVision.Scribe.Tests.Templates.Validation;
using TaxVision.Scribe.Tests.TestDoubles;

namespace TaxVision.Scribe.Tests.Platform;

/// <summary>
/// V2-F2-L09: las escrituras de plataforma de Scribe (plantillas, carril, logo del sistema y mapeos evento→plantilla)
/// dejan un registro de operador solo con sello. Sin contenido: ni HTML, ni asunto, ni bytes.
/// </summary>
public sealed class ScribeOperatorAuditTests
{
    private const string SecretSubject = "Subject-should-not-travel";
    private const string SecretHtml = "<p>{{ name }} body-should-not-travel</p>";

    [Fact]
    public async Task Creating_a_system_template_is_recorded()
    {
        var bus = new FakeMessageBus();

        var result = await CreateEmailTemplateHandler.Handle(
            new CreateEmailTemplateCommand(
                TemplateScope.System,
                null,
                true,
                "custom.platform_notice",
                "Notice",
                "Description-should-not-travel",
                Guid.NewGuid(),
                Operator: OperatorStamps.Operator
            ),
            new FakeEmailTemplateRepository(SystemTemplate("other.key")),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.TemplateCreated, record.Action);
        Assert.Equal(ScribeOperatorAudit.EmailTemplateResource, record.ResourceType);
        Assert.Equal(result.Value.Id.ToString(), record.ResourceId);
        Assert.Equal(OperatorStamps.OperatorId, record.OperatorUserId);
        Assert.Null(record.TargetTenantId);
        Assert.Contains("custom.platform_notice", record.AfterJson);
        Assert.DoesNotContain("should-not-travel", record.AfterJson);
    }

    [Fact]
    public async Task An_office_creating_its_template_is_not_recorded()
    {
        var bus = new FakeMessageBus();
        var policy = new TemplateKeyPolicy([new TemplateKeyDefinition("office.note", Overridable: true, ["name"])]);

        var result = await CreateEmailTemplateHandler.Handle(
            new CreateEmailTemplateCommand(
                TemplateScope.Tenant,
                Guid.NewGuid(),
                false,
                "office.note",
                "Office note",
                null,
                Guid.NewGuid()
            ),
            new FakeEmailTemplateRepository(SystemTemplate("other.key")),
            policy,
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Adding_a_draft_to_a_system_template_is_recorded_without_content()
    {
        var template = SystemTemplate("custom.platform_notice");
        var layout = SystemLayout("system-base");
        var bus = new FakeMessageBus();

        var result = await AddEmailTemplateDraftVersionHandler.Handle(
            new AddEmailTemplateDraftVersionCommand(
                template.Id,
                null,
                true,
                SecretSubject,
                SecretHtml,
                null,
                null,
                layout.Id,
                1,
                [new VariableDefinitionInput("name", VariableType.String, true, null, null)],
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakeTemplateStorageService(),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.TemplateDraftAdded, record.Action);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Contains("custom.platform_notice", record.AfterJson);
        Assert.DoesNotContain("should-not-travel", record.AfterJson ?? string.Empty);
        Assert.DoesNotContain("should-not-travel", record.BeforeJson ?? string.Empty);
    }

    [Fact]
    public async Task Publishing_a_system_version_is_recorded()
    {
        var storage = new FakeTemplateStorageService();
        var template = SystemTemplate("custom.platform_notice");
        var htmlFileId = Guid.NewGuid();
        storage.Seed(htmlFileId, "<p>{{ name }}</p>");
        var version = template
            .AddDraftVersion(
                SecretSubject,
                "scribe/html",
                htmlFileId,
                null,
                null,
                null,
                null,
                null,
                null,
                Guid.NewGuid(),
                1,
                [("name", VariableType.String, true, null, null)],
                DateTime.UtcNow
            )
            .Value;
        var bus = new FakeMessageBus();

        var result = await PublishEmailTemplateVersionHandler.Handle(
            new PublishEmailTemplateVersionCommand(
                template.Id,
                version.Id,
                null,
                true,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailTemplateRepository(template),
            storage,
            new EmailHtmlSafetyValidator(),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.TemplateVersionPublished, record.Action);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Contains(version.Id.ToString(), record.AfterJson);
        Assert.DoesNotContain("should-not-travel", record.AfterJson);
    }

    [Fact]
    public async Task Restoring_a_system_version_is_recorded()
    {
        var (template, first, _) = EmailTemplateRestoreTests.TwoPublishedVersions();
        var bus = new FakeMessageBus();

        var result = await RestoreEmailTemplateVersionHandler.Handle(
            new RestoreEmailTemplateVersionCommand(template.Id, first.Id, null, true, OperatorStamps.Operator),
            new FakeEmailTemplateRepository(template),
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            new FakeUnitOfWork(),
            bus,
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.TemplateVersionRestored, record.Action);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Contains(first.Id.ToString(), record.AfterJson);
    }

    [Fact]
    public async Task Changing_the_dispatch_lane_is_recorded_with_before_and_after()
    {
        var template = SystemTemplate("billing.invoice_sent");
        var layout = SystemLayout("tenant-base");
        var bus = new FakeMessageBus();

        var result = await SetTemplateDispatchScopeHandler.Handle(
            new SetTemplateDispatchScopeCommand(
                template.TemplateKey.Value,
                DispatchScopes.System,
                Guid.NewGuid(),
                OperatorStamps.Operator
            ),
            new FakeEmailTemplateRepository(template),
            new FakeEmailLayoutRepository(layout),
            new FakeUnitOfWork(),
            bus,
            NotificationTemplateSeedSource.CreateKeyPolicy(),
            TimeProvider.System,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.TemplateDispatchScopeChanged, record.Action);
        Assert.Equal(template.Id.ToString(), record.ResourceId);
        Assert.Contains("billing.invoice_sent", record.BeforeJson);
        Assert.Contains(DispatchScopes.System, record.AfterJson);
    }

    [Fact]
    public async Task Replacing_the_header_logo_is_recorded_without_bytes()
    {
        var previousFileId = Guid.NewGuid();
        var repository = FakeSystemAssetRefRepository.WithHeaderLogo(
            SystemAssetRef.Create(SystemAssetKeys.HeaderLogo, previousFileId, "image/png", 10, DateTime.UtcNow)
        );
        var newFileId = Guid.NewGuid();
        var bus = new FakeMessageBus();

        var result = await SaveSystemHeaderLogoHandler.Handle(
            new SaveSystemHeaderLogoCommand(newFileId, 64, OperatorStamps.Operator),
            repository,
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var record = OperatorStamps.SingleAudit(bus.Published);
        Assert.Equal(ScribeOperatorAudit.SystemHeaderLogoReplaced, record.Action);
        Assert.Equal(ScribeOperatorAudit.SystemAssetResource, record.ResourceType);
        Assert.Equal(SystemAssetKeys.HeaderLogo, record.ResourceId);
        Assert.Contains(previousFileId.ToString(), record.BeforeJson);
        Assert.Contains(newFileId.ToString(), record.AfterJson);
    }

    [Fact]
    public async Task The_header_logo_without_stamp_is_not_recorded()
    {
        var bus = new FakeMessageBus();

        var result = await SaveSystemHeaderLogoHandler.Handle(
            new SaveSystemHeaderLogoCommand(Guid.NewGuid(), 64),
            new FakeSystemAssetRefRepository(),
            new FakeUnitOfWork(),
            bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    [Fact]
    public async Task Creating_updating_and_deleting_a_system_mapping_is_recorded()
    {
        var mapping = Mapping();
        var repository = new SingleMappingRepository(mapping);
        var createBus = new FakeMessageBus();
        var updateBus = new FakeMessageBus();
        var deleteBus = new FakeMessageBus();

        var created = await CreateEventTemplateMappingHandler.Handle(
            new CreateEventTemplateMappingCommand(
                TemplateScope.System,
                null,
                true,
                "auth.password_reset_requested.v1",
                "auth.password_reset",
                "es-US",
                0,
                OperatorStamps.Operator
            ),
            repository,
            new FakeUnitOfWork(),
            createBus,
            default
        );
        var updated = await UpdateEventTemplateMappingHandler.Handle(
            new UpdateEventTemplateMappingCommand(
                mapping.Id,
                null,
                true,
                "auth.password_reset_v2",
                3,
                false,
                OperatorStamps.Operator
            ),
            repository,
            new FakeUnitOfWork(),
            updateBus,
            default
        );
        var deleted = await DeleteEventTemplateMappingHandler.Handle(
            new DeleteEventTemplateMappingCommand(mapping.Id, null, true, OperatorStamps.Operator),
            repository,
            new FakeUnitOfWork(),
            deleteBus,
            default
        );

        Assert.True(created.IsSuccess);
        Assert.True(updated.IsSuccess);
        Assert.True(deleted.IsSuccess);
        var createRecord = OperatorStamps.SingleAudit(createBus.Published);
        Assert.Equal(ScribeOperatorAudit.EventMappingCreated, createRecord.Action);
        Assert.Equal(ScribeOperatorAudit.EventMappingResource, createRecord.ResourceType);
        Assert.Equal(created.Value.Id.ToString(), createRecord.ResourceId);
        Assert.Contains("es-US", createRecord.AfterJson);
        var updateRecord = OperatorStamps.SingleAudit(updateBus.Published);
        Assert.Equal(ScribeOperatorAudit.EventMappingUpdated, updateRecord.Action);
        Assert.Contains("\"auth.password_reset\"", updateRecord.BeforeJson);
        Assert.Contains("auth.password_reset_v2", updateRecord.AfterJson);
        var deleteRecord = OperatorStamps.SingleAudit(deleteBus.Published);
        Assert.Equal(ScribeOperatorAudit.EventMappingDeleted, deleteRecord.Action);
        Assert.Equal(mapping.Id.ToString(), deleteRecord.ResourceId);
        Assert.Null(deleteRecord.AfterJson);
    }

    [Fact]
    public async Task A_mapping_change_without_stamp_is_not_recorded()
    {
        var mapping = Mapping();
        var bus = new FakeMessageBus();

        var updated = await UpdateEventTemplateMappingHandler.Handle(
            new UpdateEventTemplateMappingCommand(mapping.Id, null, true, "auth.password_reset", 1, true),
            new SingleMappingRepository(mapping),
            new FakeUnitOfWork(),
            bus,
            default
        );

        Assert.True(updated.IsSuccess);
        OperatorStamps.NoAudit(bus.Published);
    }

    private static EmailTemplate SystemTemplate(string key) =>
        EmailTemplate
            .CreateNew(
                TemplateScope.System,
                null,
                TemplateKey.Create(key).Value,
                "Template",
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;

    private static EmailLayout SystemLayout(string layoutKey)
    {
        var layout = EmailLayout
            .CreateNew(
                TemplateScope.System,
                null,
                LayoutKey.Create(layoutKey).Value,
                layoutKey,
                null,
                Guid.NewGuid(),
                DateTime.UtcNow
            )
            .Value;
        return layout;
    }

    private static EventTemplateMapping Mapping() =>
        EventTemplateMapping
            .CreateNew(
                TemplateScope.System,
                null,
                EventKey.Create("auth.password_reset_requested.v1").Value,
                TemplateKey.Create("auth.password_reset").Value,
                null,
                priority: 0,
                createdAtUtc: DateTime.UtcNow
            )
            .Value;

    private sealed class SingleMappingRepository(EventTemplateMapping mapping) : IEventTemplateMappingRepository
    {
        public Task AddAsync(EventTemplateMapping value, CancellationToken ct = default) => Task.CompletedTask;

        public Task<Result<EventTemplateMapping>> GetByIdAsync(Guid id, CancellationToken ct = default) =>
            Task.FromResult(
                mapping.Id == id
                    ? Result.Success(mapping)
                    : Result.Failure<EventTemplateMapping>(new Error("EventTemplateMapping.NotFound", "Not found."))
            );

        public Task<IReadOnlyList<EventTemplateMapping>> ListAsync(Guid? tenantId, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<EventTemplateMapping>>([mapping]);

        public Task<IReadOnlyList<EventTemplateMapping>> GetEnabledForEventAsync(
            EventKey eventKey,
            Guid? tenantId,
            CancellationToken ct = default
        ) => Task.FromResult<IReadOnlyList<EventTemplateMapping>>([mapping]);

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default) => Task.FromResult(true);
    }
}
