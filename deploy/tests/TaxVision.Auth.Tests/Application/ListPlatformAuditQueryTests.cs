using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Platform.Queries;
using static TaxVision.Auth.Tests.Application.PlatformAuditTestKit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F2-L03: consulta de la auditoría de operadores con filtros, tope de página y su propio registro.</summary>
public sealed class ListPlatformAuditQueryTests
{
    private static readonly Guid Auditor = Guid.NewGuid();
    private readonly AccountSessionFixture _world = new(TaxVision.Auth.Domain.Users.UserActorType.PlatformAdmin);
    private readonly FakeMessageBus _bus = new();

    [Theory]
    [InlineData(0, 500, 1, 100)]
    [InlineData(-2, 0, 1, 1)]
    [InlineData(3, 25, 3, 25)]
    public async Task Filters_and_caps_page_size(int page, int size, int expectedPage, int expectedSize)
    {
        var reader = new RecordingReader();
        var operatorId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var from = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);

        var result = await HandleAsync(
            new ListPlatformAuditQuery(
                Auditor,
                operatorId,
                tenantId,
                " platform.operator.invited ",
                from,
                to,
                page,
                size
            ),
            reader
        );

        Assert.True(result.IsSuccess);
        Assert.Equal((expectedPage, expectedSize), reader.Requested);
        Assert.Equal(
            new PlatformAuditFilter(operatorId, tenantId, "platform.operator.invited", from, to),
            reader.Filter
        );
    }

    [Fact]
    public async Task Platform_tenant_actor_is_shown_as_system()
    {
        var person = Entry();
        var result = await HandleAsync(new ListPlatformAuditQuery(Auditor), new RecordingReader(SystemEntry(), person));

        var items = result.Value.Items;
        Assert.Equal(PlatformAuditEntryResponse.SystemActor, items[0].Actor);
        Assert.Null(items[0].OperatorUserId);
        Assert.Equal(PlatformAuditEntryResponse.OperatorActor, items[1].Actor);
        Assert.Equal(person.OperatorUserId, items[1].OperatorUserId);
    }

    [Fact]
    public async Task Rejects_from_after_to()
    {
        var from = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);

        var result = await HandleAsync(
            new ListPlatformAuditQuery(Auditor, FromUtc: from, ToUtc: from.AddDays(-1)),
            new RecordingReader()
        );

        Assert.Equal(PlatformAuditErrors.RangeInvalid.Code, result.Error.Code);
    }

    [Fact]
    public async Task Reading_records_a_sensitive_read()
    {
        await HandleAsync(new ListPlatformAuditQuery(Auditor), new RecordingReader());

        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(PlatformAuditHandlers.ListedAction, audit.Action);
        Assert.Equal(Auditor, audit.OperatorUserId);
        Assert.True(audit.IsSensitiveRead);
    }

    private Task<BuildingBlocks.Results.Result<BuildingBlocks.Common.PagedResult<PlatformAuditEntryResponse>>> HandleAsync(
        ListPlatformAuditQuery query,
        RecordingReader reader
    ) =>
        ListPlatformAuditHandler.Handle(
            query,
            reader,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );
}
