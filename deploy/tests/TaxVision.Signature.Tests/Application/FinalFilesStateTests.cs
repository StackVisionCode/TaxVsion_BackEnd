using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using BuildingBlocks.Web.Results;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Requests;
using TaxVision.Signature.Application.Requests.Commands.RetrySealing;
using TaxVision.Signature.Domain.Projections;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Domain.Requests.ValueObjects;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Application;

/// <summary>La oficina ve en qué punto están los documentos finales y puede pedir otra vez un sellado fallido.</summary>
public sealed class FinalFilesStateTests
{
    private readonly InMemoryFiles _files = new();

    [Fact]
    public async Task A_request_still_being_signed_has_no_final_files_state() =>
        Assert.Null(await ReadAsync(ResealSignatureRequestCommandTests.CompletedRequest(sign: false)));

    [Fact]
    public async Task A_signed_request_is_sealing_until_its_files_are_recorded()
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        Assert.Equal(FinalFilesState.Sealing, await ReadAsync(request));

        Seal(request);
        Assert.Equal(FinalFilesState.Ready, await ReadAsync(request));
    }

    [Fact]
    public async Task A_held_final_file_waits_for_space_and_is_ready_once_saved()
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        var sealedFileId = Seal(request);
        var file = FileMetadataRef.ForHeld(request.TenantId, sealedFileId, "StorageQuota.Exceeded");
        await _files.AddAsync(file);
        Assert.Equal(FinalFilesState.WaitingForSpace, await ReadAsync(request));

        file.MarkAvailable("key", "application/pdf", 10, new string('a', 64));
        Assert.Equal(FinalFilesState.Ready, await ReadAsync(request));
    }

    [Fact]
    public async Task A_failed_seal_is_reported_and_the_office_can_ask_for_it_again()
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        request.MarkSealingFailed(DateTime.UtcNow);
        Assert.Equal(FinalFilesState.Failed, await ReadAsync(request));
        var bus = new CapturingBus();
        var unitOfWork = new CountingUnitOfWork();

        var result = await RetryAsync(request, bus, unitOfWork);

        Assert.True(result.IsSuccess);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Single(bus.Messages.OfType<SignatureDocumentsReadyForSealingIntegrationEvent>());
        Assert.Equal(FinalFilesState.Sealing, await ReadAsync(request));
    }

    [Fact]
    public async Task A_seal_that_did_not_fail_is_not_requested_again()
    {
        var bus = new CapturingBus();

        var result = await RetryAsync(
            ResealSignatureRequestCommandTests.CompletedRequest(),
            bus,
            new CountingUnitOfWork()
        );

        Assert.Equal(RetryFailedSealingHandler.NotFailed, result.Error);
        Assert.Equal(409, result.Error.ToHttpStatusCode());
        Assert.Empty(bus.Messages);
    }

    private Task<FinalFilesState?> ReadAsync(SignatureRequest request) =>
        new FinalFilesStateReader(_files).ReadAsync(request, CancellationToken.None);

    private static Guid Seal(SignatureRequest request)
    {
        var sealedFileId = Guid.NewGuid();
        Assert.True(
            request.MarkSealed(sealedFileId, DocumentHash.Create(new string('b', 64)).Value, Guid.NewGuid()).IsSuccess
        );
        return sealedFileId;
    }

    private static Task<BuildingBlocks.Results.Result> RetryAsync(
        SignatureRequest request,
        CapturingBus bus,
        CountingUnitOfWork unitOfWork
    ) =>
        RetrySealingHandler.Handle(
            new RetrySealingCommand(request.TenantId, request.Id),
            new SingleRequestRepository(request),
            unitOfWork,
            bus,
            new FixedCorrelation(),
            CancellationToken.None
        );
}
