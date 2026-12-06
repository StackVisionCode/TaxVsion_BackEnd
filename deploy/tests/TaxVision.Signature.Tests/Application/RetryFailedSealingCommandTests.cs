using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Signature.Application.Admin;
using TaxVision.Signature.Application.Platform;
using TaxVision.Signature.Domain.Requests;
using TaxVision.Signature.Tests.Application.Offboarding;
using TaxVision.Signature.Tests.Delivery;

namespace TaxVision.Signature.Tests.Application;

/// <summary>
/// La consola reintenta el sellado de una solicitud con el sellado fallido: limpia la marca, vuelve a pedir el sellado
/// y deja el registro del operador. Una solicitud que no falló no se toca.
/// </summary>
public sealed class RetryFailedSealingCommandTests
{
    private const string Reason = "TSA was down, retrying the seal";

    private static readonly PlatformOperatorStamp Operator = new(Guid.NewGuid(), "203.0.113.7", "trace-ops");

    [Fact]
    public async Task A_failed_seal_is_requested_again_and_audited()
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        request.MarkSealingFailed(DateTime.UtcNow);
        var bus = new CapturingBus();
        var unitOfWork = new CountingUnitOfWork();

        var result = await HandleAsync(request, bus, unitOfWork, Reason);

        Assert.True(result.IsSuccess);
        Assert.Equal((request.Id, 1), (result.Value.SignatureRequestId, result.Value.DocumentCount));
        Assert.Null(request.SealingFailedAtUtc);
        Assert.Equal(1, unitOfWork.Saves);
        Assert.Single(bus.Messages.OfType<SignatureDocumentsReadyForSealingIntegrationEvent>());
        var audit = Assert.Single(bus.Messages.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(SignatureOperatorAudit.SealingRetried, audit.Action);
        Assert.Equal(request.TenantId, audit.TargetTenantId);
        Assert.Equal(Reason, audit.Reason);
    }

    [Fact]
    public async Task A_request_whose_sealing_did_not_fail_is_left_alone()
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        var bus = new CapturingBus();
        var unitOfWork = new CountingUnitOfWork();

        var result = await HandleAsync(request, bus, unitOfWork, Reason);

        Assert.Equal(RetryFailedSealingHandler.NotFailed, result.Error);
        Assert.Equal(0, unitOfWork.Saves);
        Assert.Empty(bus.Messages);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    public async Task A_reason_is_required(string? reason)
    {
        var request = ResealSignatureRequestCommandTests.CompletedRequest();
        request.MarkSealingFailed(DateTime.UtcNow);
        var bus = new CapturingBus();

        var result = await HandleAsync(request, bus, new CountingUnitOfWork(), reason);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.NotNull(request.SealingFailedAtUtc);
        Assert.Empty(bus.Messages);
    }

    [Fact]
    public void The_response_carries_only_metadata()
    {
        var properties = typeof(ResealReport).GetProperties().Select(p => (p.Name, p.PropertyType)).ToArray();

        Assert.Equal([("SignatureRequestId", typeof(Guid)), ("DocumentCount", typeof(int))], properties);
    }

    private static Task<BuildingBlocks.Results.Result<ResealReport>> HandleAsync(
        SignatureRequest request,
        CapturingBus bus,
        CountingUnitOfWork unitOfWork,
        string? reason
    ) =>
        RetryFailedSealingHandler.Handle(
            new RetryFailedSealingCommand(request.TenantId, request.Id, reason, Operator),
            new SingleRequestRepository(request),
            unitOfWork,
            bus,
            new FixedCorrelation(),
            NullLogger<RetryFailedSealingCommand>.Instance,
            CancellationToken.None
        );
}
