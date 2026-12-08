using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using TaxVision.Signature.Application.Projections.CloudStorageEvents;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Projections;

/// <summary>Un archivo en espera de espacio no tiene resultado final, y luego puede quedar disponible.</summary>
public sealed class FileHeldForQuotaConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private readonly InMemoryFiles _files = new();
    private readonly Guid _fileId = Guid.NewGuid();

    [Fact]
    public async Task A_held_file_waits_and_becomes_available_later()
    {
        await HandleAsync();
        await HandleAsync();

        var file = await _files.GetByFileIdAsync(TenantId, _fileId);
        Assert.Equal(FileScanStatus.Held, file!.Status);
        Assert.False(file.HasScanOutcome);

        file.MarkAvailable("key", "image/png", 10, new string('a', 64));
        Assert.Equal(FileScanStatus.Available, file.Status);
        Assert.Null(file.RejectionReason);
    }

    [Fact]
    public async Task A_late_hold_does_not_hide_an_available_file()
    {
        _files.Available(TenantId, _fileId, 10);

        await HandleAsync();

        Assert.Equal(FileScanStatus.Available, (await _files.GetByFileIdAsync(TenantId, _fileId))!.Status);
    }

    private Task HandleAsync() =>
        FileHeldForQuotaConsumer.Handle(
            new FileHeldForQuotaIntegrationEvent
            {
                TenantId = TenantId,
                FileId = _fileId,
                RequestingService = "signature",
                SizeBytes = 10,
                Reason = "StorageQuota.Exceeded",
            },
            _files,
            new SavingUnitOfWork(),
            new FixedCorrelation(),
            CancellationToken.None
        );
}
