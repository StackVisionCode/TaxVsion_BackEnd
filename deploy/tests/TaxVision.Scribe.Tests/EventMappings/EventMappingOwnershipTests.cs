using BuildingBlocks.Results;
using BuildingBlocks.Web.Results;
using Microsoft.AspNetCore.Http;
using TaxVision.Scribe.Application.EventMappings;
using TaxVision.Scribe.Application.EventMappings.Commands;
using TaxVision.Scribe.Domain;
using TaxVision.Scribe.Domain.EventMappings;
using TaxVision.Scribe.Domain.ValueObjects;
using TaxVision.Scribe.Tests.Rendering;

namespace TaxVision.Scribe.Tests.EventMappings;

// SCR-SEC-01: los mappings los gestiona solo la plataforma; una oficina no crea, edita ni borra ninguno.
public sealed class EventMappingOwnershipTests
{
    private const string NotAllowed = "EventTemplateMapping.TenantMappingsNotAllowed";
    private static readonly Guid OfficeId = Guid.NewGuid();

    [Fact]
    public async Task Office_cannot_create_update_or_delete_a_mapping()
    {
        var own = Mapping(TemplateScope.Tenant, OfficeId);
        var repository = new SingleMappingRepository(own);
        var unitOfWork = new FakeUnitOfWork();

        var created = await CreateEventTemplateMappingHandler.Handle(
            new CreateEventTemplateMappingCommand(
                TemplateScope.Tenant,
                OfficeId,
                false,
                "auth.password_reset_requested.v1",
                "office.reset",
                null,
                0
            ),
            repository,
            unitOfWork,
            new FakeMessageBus(),
            default
        );
        var updated = await UpdateEventTemplateMappingHandler.Handle(
            new UpdateEventTemplateMappingCommand(own.Id, OfficeId, false, "office.reset", 5, true),
            repository,
            unitOfWork,
            new FakeMessageBus(),
            default
        );
        var deleted = await DeleteEventTemplateMappingHandler.Handle(
            new DeleteEventTemplateMappingCommand(own.Id, OfficeId, false),
            repository,
            unitOfWork,
            new FakeMessageBus(),
            default
        );

        Assert.Equal(NotAllowed, created.Error.Code);
        Assert.Equal(NotAllowed, updated.Error.Code);
        Assert.Equal(NotAllowed, deleted.Error.Code);
        Assert.Equal(StatusCodes.Status403Forbidden, created.Error.ToHttpStatusCode());
        Assert.False(repository.Added);
        Assert.False(repository.Removed);
        Assert.Equal("auth.password_reset", own.TemplateKey.Value);
        Assert.Equal(0, unitOfWork.SaveChangesCallCount);
    }

    [Fact]
    public async Task Platform_admin_still_manages_system_mappings()
    {
        var system = Mapping(TemplateScope.System, null);
        var repository = new SingleMappingRepository(system);

        var created = await CreateEventTemplateMappingHandler.Handle(
            new CreateEventTemplateMappingCommand(
                TemplateScope.System,
                null,
                true,
                "auth.password_reset_requested.v1",
                "auth.password_reset",
                "es-US",
                0
            ),
            repository,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            default
        );
        var updated = await UpdateEventTemplateMappingHandler.Handle(
            new UpdateEventTemplateMappingCommand(system.Id, null, true, "auth.password_reset", 1, true),
            repository,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            default
        );

        Assert.True(created.IsSuccess);
        Assert.True(updated.IsSuccess);
    }

    private static EventTemplateMapping Mapping(TemplateScope scope, Guid? tenantId) =>
        EventTemplateMapping
            .CreateNew(
                scope,
                tenantId,
                EventKey.Create("auth.password_reset_requested.v1").Value,
                TemplateKey.Create("auth.password_reset").Value,
                null,
                priority: 0,
                createdAtUtc: DateTime.UtcNow
            )
            .Value;

    private sealed class SingleMappingRepository(EventTemplateMapping mapping) : IEventTemplateMappingRepository
    {
        public bool Added { get; private set; }
        public bool Removed { get; private set; }

        public Task AddAsync(EventTemplateMapping value, CancellationToken ct = default)
        {
            Added = true;
            return Task.CompletedTask;
        }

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

        public Task<bool> RemoveAsync(Guid id, CancellationToken ct = default)
        {
            Removed = true;
            return Task.FromResult(true);
        }
    }
}
