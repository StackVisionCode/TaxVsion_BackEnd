using BuildingBlocks.Platform.OperatorAudit;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Administration;
using TaxVision.CloudStorage.Application.Moderation;
using TaxVision.CloudStorage.Domain.Audit;
using TaxVision.CloudStorage.Domain.Files;
using TaxVision.CloudStorage.Domain.Moderation;
using TaxVision.CloudStorage.Domain.Sharing;
using TaxVision.CloudStorage.Tests.Domain;

namespace TaxVision.CloudStorage.Tests.Application;

/// <summary>PC-20 (D-106): bloquear y conservar cualquier archivo desde la consola, y deshacerlo.</summary>
public sealed class EvidenceBlockHandlerTests
{
    private const string Reason = "Abuse complaint received by email";
    private static readonly RequestAuditContext Audit = new("127.0.0.1", "tests", "corr-block");
    private readonly FakeFileObjectRepository _files = new();
    private readonly FakeShareLinkRepository _shares = new();
    private readonly FakeModerationCaseRepository _cases = new();
    private readonly FakeStorageAuditRepository _audit = new();
    private readonly FakeMessageBus _bus = new();
    private readonly FakeUnitOfWork _unitOfWork = new();
    private readonly FakeSystemClock _clock = new(DateTime.UtcNow);

    private FileObject SeedAvailable()
    {
        var file = FileObjectReviewTransitionTests.PendingReview();
        Assert.True(file.ApproveReview(_clock.UtcNow).IsSuccess);
        _files.Seed(file);
        return file;
    }

    private Task<BuildingBlocks.Results.Result<ModerationFileView>> BlockAsync(
        FileObject file,
        string? ticket = "SUP-9",
        string? reason = Reason
    ) =>
        BlockFileAsEvidenceHandler.Handle(
            new BlockFileAsEvidenceCommand(file.TenantId, file.Id, Guid.NewGuid(), reason, Audit, TicketId: ticket),
            _files,
            _cases,
            _audit,
            _clock,
            _unitOfWork,
            _bus,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<ModerationFileView>> UndoAsync(FileObject file) =>
        UndoEvidenceBlockHandler.Handle(
            new UndoEvidenceBlockCommand(
                file.TenantId,
                file.Id,
                Guid.NewGuid(),
                "Blocked the wrong file",
                Audit,
                TicketId: "SUP-9"
            ),
            _files,
            _cases,
            _audit,
            _clock,
            _unitOfWork,
            _bus,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<ModerationFileView>> FindAsync(
        Guid? tenantId = null,
        Guid? fileId = null,
        string? link = null,
        string? ticket = "SUP-9"
    ) =>
        FindModerationFileHandler.Handle(
            new FindModerationFileQuery(tenantId, fileId, link, TicketId: ticket),
            new Lookup(_files),
            _files,
            _shares,
            _cases,
            _bus,
            CancellationToken.None
        );

    [Fact]
    public async Task An_available_file_is_blocked_preserved_and_ready_for_an_ncmec_case()
    {
        var file = SeedAvailable();

        var result = await BlockAsync(file);

        Assert.True(result.IsSuccess);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
        Assert.Equal(LegalHoldOrigin.TaxOffix, file.LegalHoldOrigin);
        Assert.Equal(FileErrors.LegalHold, file.SoftDelete(_clock.UtcNow, TimeSpan.FromDays(1)).Error);
        Assert.Equal("SUP-9", Assert.Single(_cases.Items).TicketId);
        Assert.True(result.Value.CanUndo);
        Assert.False(result.Value.CanBlock);
        // El objeto no se mueve: sigue contando en la cuota.
        Assert.Equal(QuotaFootprint.Used, file.QuotaFootprint);

        var started = await ReportContentReviewFileHandler.Handle(
            new ReportContentReviewFileCommand(
                file.TenantId,
                file.Id,
                Guid.NewGuid(),
                "Apparent CSAM",
                Audit,
                TicketId: "SUP-9"
            ),
            _files,
            _cases,
            _audit,
            _clock,
            _unitOfWork,
            _bus,
            CancellationToken.None
        );
        Assert.True(started.IsSuccess);
        Assert.Equal(ContentModerationErrors.NcmecReportAlreadyStarted, (await UndoAsync(file)).Error);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
    }

    [Fact]
    public async Task The_office_is_not_told_why()
    {
        var file = SeedAvailable();
        // Lo que ya tenía pendiente no cuenta: solo lo que añade el bloqueo.
        file.ClearDomainEvents();

        await BlockAsync(file);

        Assert.DoesNotContain("NCMEC", file.ScanReport, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(file.DomainEvents);
        Assert.Empty(_bus.Published);
        Assert.Contains(_audit.Logs, log => log.Action == "moderation.evidence_blocked");
        var office = await ListStorageAuditHandler.Handle(
            new ListStorageAuditQuery(file.TenantId, 0, 50),
            _audit,
            CancellationToken.None
        );
        Assert.Empty(office);
    }

    [Fact]
    public async Task Undoing_a_mistake_gives_the_file_back_with_the_hold_of_the_office()
    {
        var file = SeedAvailable();
        Assert.True(file.PlaceLegalHold(LegalHoldOrigin.Firm).IsSuccess);
        await BlockAsync(file);

        var result = await UndoAsync(file);

        Assert.True(result.IsSuccess);
        Assert.Equal(FileStatus.Available, file.Status);
        Assert.True(file.IsLegalHeld);
        Assert.Equal(LegalHoldOrigin.Firm, file.LegalHoldOrigin);
        Assert.False(Assert.Single(_cases.Items).IsOpen);
        Assert.Equal(ContentModerationErrors.FileNotBlockedHere, (await UndoAsync(file)).Error);
    }

    [Fact]
    public async Task A_file_in_the_recycle_bin_is_preserved_and_comes_back_blocked()
    {
        var file = SeedAvailable();
        Assert.True(file.SoftDelete(_clock.UtcNow, TimeSpan.FromDays(30)).IsSuccess);

        Assert.True((await BlockAsync(file)).IsSuccess);

        Assert.Equal(FileStatus.SoftDeleted, file.Status);
        Assert.True(file.IsLegalHeld);
        Assert.True(file.Restore().IsSuccess);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
    }

    [Theory]
    [InlineData(null, Reason)]
    [InlineData("SUP-9", "short")]
    public async Task Without_a_ticket_or_a_reason_nothing_changes(string? ticket, string reason)
    {
        var file = SeedAvailable();

        Assert.True((await BlockAsync(file, ticket, reason)).IsFailure);

        Assert.Equal(FileStatus.Available, file.Status);
        Assert.False(file.IsLegalHeld);
        Assert.Empty(_cases.Items);
        Assert.Empty(_audit.Logs);
    }

    [Fact]
    public async Task Closing_a_dmca_notice_does_not_release_a_preserved_file()
    {
        var file = SeedAvailable();
        Assert.True(file.BlockForTakedown(_clock.UtcNow).IsSuccess);
        Assert.True(file.PlaceLegalHold(LegalHoldOrigin.Dmca).IsSuccess);
        await BlockAsync(file);

        Assert.True(file.ReinstateFromTakedown(_clock.UtcNow).IsFailure);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);

        // Deshacer el bloqueo lo deja como estaba: bloqueado por el DMCA.
        Assert.True((await UndoAsync(file)).IsSuccess);
        Assert.Equal(FileStatus.BlockedByPolicy, file.Status);
        Assert.Equal(LegalHoldOrigin.Dmca, file.LegalHoldOrigin);
    }

    [Fact]
    public async Task A_file_is_found_by_id_by_a_share_link_or_by_any_link_with_its_id()
    {
        var file = SeedAvailable();
        var (link, token) = ShareLink
            .Create(
                Guid.NewGuid(),
                file.TenantId,
                file.Id,
                ShareResourceType.File,
                ShareVisibility.Public,
                SharePermission.Download,
                null,
                null,
                null,
                Guid.NewGuid(),
                _clock.UtcNow
            )
            .Value;
        _shares.Seed(link);

        foreach (
            var found in new[]
            {
                await FindAsync(file.TenantId, file.Id),
                await FindAsync(fileId: file.Id),
                await FindAsync(link: $"https://office.taxoffix.io/s/{token}"),
                await FindAsync(link: $"https://files.taxoffix.io/storage/public/avatars/{file.Id}?v=2"),
            }
        )
        {
            Assert.True(found.IsSuccess);
            Assert.Equal(file.Id, found.Value.File.FileId);
            Assert.True(found.Value.CanBlock);
        }
        Assert.Equal(FileErrors.NotFound, (await FindAsync(Guid.NewGuid(), link: $"https://x.io/s/{token}")).Error);
        Assert.Equal(FileErrors.NotFound, (await FindAsync(link: "https://x.io/nothing")).Error);
        Assert.Equal(PlatformTicket.Required, (await FindAsync(fileId: file.Id, ticket: null)).Error);
    }

    [Fact]
    public async Task A_folder_link_asks_for_the_file()
    {
        var (link, token) = ShareLink
            .Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                ShareResourceType.Folder,
                ShareVisibility.Public,
                SharePermission.Download,
                null,
                null,
                null,
                Guid.NewGuid(),
                _clock.UtcNow
            )
            .Value;
        _shares.Seed(link);

        Assert.Equal(
            ContentModerationErrors.FolderLink,
            (await FindAsync(link: $"https://x.io/storage/public/{token}/folder")).Error
        );
    }

    private sealed class Lookup(FakeFileObjectRepository files) : IModerationFileLookup
    {
        public Task<Guid?> FindTenantAsync(Guid fileId, CancellationToken ct) =>
            Task.FromResult(files.All().Where(f => f.Id == fileId).Select(f => (Guid?)f.TenantId).SingleOrDefault());
    }
}
