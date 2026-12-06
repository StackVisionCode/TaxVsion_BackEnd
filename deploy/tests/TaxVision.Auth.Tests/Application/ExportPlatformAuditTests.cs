using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Auth.Application.Platform.Queries;
using static TaxVision.Auth.Tests.Application.PlatformAuditTestKit;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F2-L03: exportación CSV acotada (31 días, 50 000 filas), sin fórmulas y con su propio registro.</summary>
public sealed class ExportPlatformAuditTests
{
    private static readonly Guid Auditor = Guid.NewGuid();
    private static readonly DateTime From = new(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly AccountSessionFixture _world = new(TaxVision.Auth.Domain.Users.UserActorType.PlatformAdmin);
    private readonly FakeMessageBus _bus = new();

    [Fact]
    public async Task Rejects_ranges_over_31_days()
    {
        var reader = new RecordingReader();

        var result = await HandleAsync(
            new ExportPlatformAuditCommand(Auditor, From, From.AddDays(31).AddSeconds(1)),
            reader
        );

        Assert.Equal(PlatformAuditErrors.ExportRangeTooLong.Code, result.Error.Code);
        Assert.Null(reader.Take);
    }

    [Fact]
    public async Task Accepts_exactly_31_days()
    {
        var result = await HandleAsync(
            new ExportPlatformAuditCommand(Auditor, From, From.AddDays(31)),
            new RecordingReader()
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
    }

    [Fact]
    public async Task Rejects_more_than_50000_rows()
    {
        var reader = new RecordingReader(
            Enumerable.Range(0, ExportPlatformAuditHandler.MaxRows + 1).Select(_ => Entry()).ToArray()
        );

        var result = await HandleAsync(new ExportPlatformAuditCommand(Auditor, From, From.AddDays(7)), reader);

        Assert.Equal(ExportPlatformAuditHandler.MaxRows + 1, reader.Take);
        Assert.Equal(PlatformAuditErrors.ExportTooLarge.Code, result.Error.Code);
    }

    [Fact]
    public async Task Csv_neutralizes_formula_cells_and_shows_system()
    {
        var reader = new RecordingReader(SystemEntry(), Entry(reason: "=HYPERLINK(\"http://x\") clicked"));

        var result = await HandleAsync(new ExportPlatformAuditCommand(Auditor, From, From.AddDays(7)), reader);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.Equal(2, result.Value.Rows.Count);
        var cells = result.Value.Rows.SelectMany(row => row).Where(cell => cell is not null).ToList();
        Assert.Contains(cells, cell => cell!.StartsWith("'=HYPERLINK", StringComparison.Ordinal));
        Assert.DoesNotContain(cells, cell => cell!.StartsWith('='));
        Assert.Equal(PlatformAuditEntryResponse.SystemActor, result.Value.Rows[0][2]);
    }

    [Fact]
    public async Task Export_records_a_sensitive_read()
    {
        await HandleAsync(new ExportPlatformAuditCommand(Auditor, From, From.AddDays(1)), new RecordingReader());

        var audit = Assert.Single(_bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(PlatformAuditHandlers.ExportedAction, audit.Action);
        Assert.True(audit.IsSensitiveRead);
    }

    private Task<Result<PlatformAuditExport>> HandleAsync(ExportPlatformAuditCommand command, RecordingReader reader) =>
        ExportPlatformAuditHandler.Handle(
            command,
            reader,
            _world.Request,
            _world.Correlation,
            AuditOn,
            _world.UnitOfWork,
            _bus,
            CancellationToken.None
        );
}
