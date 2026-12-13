using BuildingBlocks.Platform.OperatorAudit;
using Microsoft.Extensions.Options;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Configuration;
using TaxVision.CloudStorage.Application.Files.Commands;
using TaxVision.CloudStorage.Application.Moderation;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Tests.Domain;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>F1-10 (PC-04, PC-09): vista previa solo dentro de un caso con ticket; reporte manual a NCMEC.</summary>
public sealed class ModerationCaseHandlerTests
{
    private static readonly RequestAuditContext Audit = new("127.0.0.1", "tests", "corr-case");
    private readonly CloudStorageOptions _options = new();
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeObjectStorage _storage = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeModerationCaseRepository _cases = new();
    private readonly FakeMessageBus _bus = new();
    private readonly FakeSystemClock _clock = new(DateTime.UtcNow);

    private FileObject Seed()
    {
        var file = FileObjectReviewTransitionTests.PendingReview();
        _files.Seed(file);
        _storage.Existing.Add((_options.QuarantineBucket, file.ObjectKey));
        return file;
    }

    private Task<BuildingBlocks.Results.Result<ContentReviewPreviewView>> PreviewAsync(
        FileObject file,
        string? ticket
    ) =>
        PreviewContentReviewFileHandler.Handle(
            new PreviewContentReviewFileCommand(file.TenantId, file.Id, Guid.NewGuid(), Audit, TicketId: ticket),
            _files,
            _cases,
            _storage,
            _audit,
            Options.Create(_options),
            new FakeStoragePlatformSettingsProvider(),
            _clock,
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<ReportContentReviewFileResponse>> ReportAsync(
        FileObject file,
        string? ticket
    ) =>
        ReportContentReviewFileHandler.Handle(
            new ReportContentReviewFileCommand(
                file.TenantId,
                file.Id,
                Guid.NewGuid(),
                "Matches known material",
                Audit,
                TicketId: ticket
            ),
            _files,
            _cases,
            _audit,
            _clock,
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

    [Fact]
    public async Task Preview_without_a_ticket_is_refused_and_nothing_is_signed()
    {
        var file = Seed();

        var result = await PreviewAsync(file, ticket: null);

        Assert.Equal(PlatformTicket.Required, result.Error);
        Assert.Empty(_storage.PresignedWithDisposition);
        Assert.Empty(_audit.Logs);
        Assert.Empty(_cases.Items);
    }

    [Fact]
    public async Task Preview_opens_a_case_with_the_ticket_and_reuses_it()
    {
        var file = Seed();

        Assert.True((await PreviewAsync(file, "SUP-1")).IsSuccess);
        Assert.True((await PreviewAsync(file, "SUP-1")).IsSuccess);

        var item = Assert.Single(_cases.Items);
        Assert.Equal("SUP-1", item.TicketId);
        Assert.Equal(file.Id, item.FileId);
        Assert.All(
            _audit.Logs.Where(l => l.Action == "moderation.preview"),
            l => Assert.Contains(item.Id.ToString(), l.Details)
        );
    }

    [Theory]
    [InlineData(LegalHoldOrigin.Firm)]
    [InlineData(LegalHoldOrigin.Dmca)]
    public async Task Starting_the_ncmec_report_takes_over_a_hold_of_the_office_or_dmca(LegalHoldOrigin origin)
    {
        var file = Seed();
        file.PlaceLegalHold(origin);

        Assert.True((await ReportAsync(file, "SUP-2")).IsSuccess);

        // La oficina puede quitar la suya, pero no la de la evidencia.
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
        file.LiftLegalHold(LegalHoldOrigin.Firm);
        Assert.True(file.IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
    }

    [Fact]
    public async Task The_queue_shows_the_latest_case_even_if_it_is_closed()
    {
        var file = Seed();
        await ReportAsync(file, "SUP-2");
        var item = Assert.Single(_cases.Items);
        Assert.True(item.RecordCyberTiplineReport("123456789", _clock.UtcNow).IsSuccess);

        var queue = await ListContentReviewQueueHandler.Handle(
            new ListContentReviewQueueQuery(FileStatus.PendingReview, 0, 10),
            new SingleQueue(file),
            _cases,
            CancellationToken.None
        );

        Assert.Equal("123456789", Assert.Single(queue.Value).Case?.CyberTiplineReportNumber);
    }

    [Fact]
    public async Task Starting_the_ncmec_report_opens_the_case_holds_the_file_and_returns_the_cybertipline()
    {
        var file = Seed();

        var result = await ReportAsync(file, "SUP-2");

        Assert.True(result.IsSuccess);
        var item = Assert.Single(_cases.Items);
        Assert.Equal(ModerationCaseState.NcmecReportStarted, item.State);
        Assert.Equal(item.Id, result.Value.CaseId);
        Assert.Equal(NcmecProcedure.CyberTiplineUrl, result.Value.CyberTiplineUrl);
        Assert.True(file.IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
    }

    [Fact]
    public async Task Starting_the_ncmec_report_without_a_ticket_is_refused()
    {
        var file = Seed();

        var result = await ReportAsync(file, ticket: null);

        Assert.Equal(PlatformTicket.Required, result.Error);
        Assert.False(file.IsLegalHeld);
    }

    [Fact]
    public async Task Recording_the_cybertipline_number_closes_the_case_and_is_audited()
    {
        var file = Seed();
        await ReportAsync(file, "SUP-3");

        var result = await RecordCyberTiplineReportHandler.Handle(
            new RecordCyberTiplineReportCommand(file.TenantId, file.Id, Guid.NewGuid(), "987654", Audit),
            _cases,
            _audit,
            _clock,
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        var item = Assert.Single(_cases.Items);
        Assert.Equal("987654", item.CyberTiplineReportNumber);
        Assert.False(item.IsOpen);
        Assert.Contains(_audit.Logs, l => l.Action == "moderation.ncmec_reported");
    }

    [Fact]
    public async Task Recording_the_number_without_a_started_report_is_refused()
    {
        var file = Seed();

        var result = await RecordCyberTiplineReportHandler.Handle(
            new RecordCyberTiplineReportCommand(file.TenantId, file.Id, Guid.NewGuid(), "987654", Audit),
            _cases,
            _audit,
            _clock,
            new FakeUnitOfWork(),
            _bus,
            CancellationToken.None
        );

        Assert.Equal(ContentModerationErrors.NcmecReportNotStarted, result.Error);
    }

    [Fact]
    public async Task The_queue_shows_the_open_case_of_each_file()
    {
        var file = Seed();
        await ReportAsync(file, "SUP-4");

        var queue = await ListContentReviewQueueHandler.Handle(
            new ListContentReviewQueueQuery(FileStatus.PendingReview, 0, 10),
            new SingleQueue(file),
            _cases,
            CancellationToken.None
        );

        var row = Assert.Single(queue.Value);
        Assert.NotNull(row.Case);
        Assert.Equal("SUP-4", row.Case!.TicketId);
        Assert.Equal(nameof(ModerationCaseState.NcmecReportStarted), row.Case.State);
    }

    private sealed class SingleQueue(FileObject file) : IContentReviewQueue
    {
        public Task<IReadOnlyList<FileObject>> ListAsync(FileStatus status, int skip, int take, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<FileObject>>([file]);
    }
}

internal sealed class FakeModerationCaseRepository : IModerationCaseRepository
{
    public List<ModerationCase> Items { get; } = [];

    public Task<ModerationCase?> GetOpenAsync(Guid tenantId, Guid fileId, CancellationToken ct) =>
        Task.FromResult(Items.FirstOrDefault(c => c.TenantId == tenantId && c.FileId == fileId && c.IsOpen));

    public Task<IReadOnlyList<ModerationCase>> ListForFilesAsync(
        IReadOnlyCollection<Guid> fileIds,
        CancellationToken ct
    ) =>
        Task.FromResult<IReadOnlyList<ModerationCase>>(
            Items.Where(c => fileIds.Contains(c.FileId)).OrderByDescending(c => c.OpenedAtUtc).ToList()
        );

    public void Add(ModerationCase item) => Items.Add(item);
}
