using Microsoft.EntityFrameworkCore;
using TaxVision.FinancialInsights.Application.Imports.Abstractions;
using TaxVision.FinancialInsights.Application.Imports.Processing;
using TaxVision.FinancialInsights.Domain.Imports;
using TaxVision.FinancialInsights.Tests.TestDoubles;

namespace TaxVision.FinancialInsights.Tests.Application;

/// <summary>
/// Un archivo del portal cuyo aviso de escaneo se perdió: el worker pregunta a CloudStorage y este comando cierra el
/// documento, para que el lote no se quede abierto para siempre.
/// </summary>
public sealed class SettlePendingScanHandlerTests
{
    private static readonly string Hash = new('a', 64);
    private readonly Guid _tenant = Guid.NewGuid();
    private readonly Guid _customer = Guid.NewGuid();

    [Fact]
    public async Task A_file_whose_scan_passed_becomes_ready_with_its_content_hash()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var document = await Waiting(h);

        var settled = await Settle(h, document.FileId, ImportFileState.Ready, Hash.ToUpperInvariant());

        Assert.Equal(ImportDocumentStatus.Ready, settled.Value);
        Assert.Equal(Hash, (await Stored(h, document)).ContentHash);
    }

    [Fact]
    public async Task A_file_the_client_already_imported_is_rejected_as_a_duplicate()
    {
        await using var h = new FinancialTestHarness(_tenant);
        await Settle(h, (await Waiting(h)).FileId, ImportFileState.Ready, Hash);
        var copy = await Waiting(h);

        var settled = await Settle(h, copy.FileId, ImportFileState.Ready, Hash);

        Assert.Equal(ImportDocumentStatus.Rejected, settled.Value);
        Assert.Equal("DuplicateFile", (await Stored(h, copy)).FailureReason);
    }

    [Fact]
    public async Task A_file_that_did_not_pass_the_scan_is_rejected()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var document = await Waiting(h);

        var settled = await Settle(h, document.FileId, ImportFileState.Ineligible);

        Assert.Equal(ImportDocumentStatus.Rejected, settled.Value);
        Assert.Equal("FileNotEligible", (await Stored(h, document)).FailureReason);
    }

    [Fact]
    public async Task A_file_still_being_scanned_waits_until_the_time_limit_and_then_is_rejected()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var document = await Waiting(h);

        var waiting = await Settle(h, document.FileId, ImportFileState.AwaitingScan);
        var unknown = await Settle(h, document.FileId, ImportFileState.Unavailable, timedOut: true);
        var expired = await Settle(h, document.FileId, ImportFileState.AwaitingScan, timedOut: true);

        Assert.Equal(ImportDocumentStatus.AwaitingScan, waiting.Value);
        // Sin respuesta de CloudStorage no se rechaza nada, por viejo que sea.
        Assert.Equal(ImportDocumentStatus.AwaitingScan, unknown.Value);
        Assert.Equal(ImportDocumentStatus.Rejected, expired.Value);
        Assert.Equal("ScanTimeout", (await Stored(h, document)).FailureReason);
    }

    [Fact]
    public async Task A_document_that_already_left_the_wait_is_not_touched()
    {
        await using var h = new FinancialTestHarness(_tenant);
        var document = await Waiting(h);
        await Settle(h, document.FileId, ImportFileState.Ready, Hash);

        var again = await Settle(h, document.FileId, ImportFileState.Ineligible);
        var missing = await Settle(h, Guid.NewGuid(), ImportFileState.Ready);

        Assert.Equal("Import.InvalidTransition", again.Error.Code);
        Assert.Equal(ImportDocumentStatus.Ready, (await Stored(h, document)).Status);
        Assert.Equal("Import.DocumentNotFound", missing.Error.Code);
    }

    private async Task<ImportDocument> Waiting(FinancialTestHarness h)
    {
        var batch = ImportBatch
            .Create(_tenant, _customer, Guid.NewGuid(), [Guid.NewGuid()], ImportBatchSource.Portal)
            .Value;
        Assert.True(await h.Batches.TryAddAsync(batch, CancellationToken.None));
        return batch.Documents[0];
    }

    private static Task<ImportDocument> Stored(FinancialTestHarness h, ImportDocument document) =>
        h.Db.ImportDocuments.IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == document.Id);

    private Task<BuildingBlocks.Results.Result<ImportDocumentStatus>> Settle(
        FinancialTestHarness h,
        Guid fileId,
        ImportFileState state,
        string? contentHash = null,
        bool timedOut = false
    ) =>
        SettlePendingScanHandler.Handle(
            new SettlePendingScanCommand(_tenant, fileId, state, contentHash, timedOut),
            h.Batches,
            h.Db,
            CancellationToken.None
        );
}
