using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>Al publicar o recordar, una solicitud por operador activo que no firmó la versión vigente.</summary>
public sealed class RequestPendingAttestationsTests
{
    [Fact]
    public async Task Sends_one_request_per_unsigned_active_operator()
    {
        var (signed, pendingOne, pendingTwo) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var notice = OperatorAttestationTests.Published(4);
        var attestations = new InMemoryOperatorAttestationRepository();
        attestations.Attestations.Add(
            OperatorAttestation.Sign(signed, notice, notice.Id, "Signed Operator", true, null, DateTime.UtcNow).Value
        );
        var bus = new FakeMessageBus();
        var requestId = Guid.NewGuid();

        var pending = await RequestPendingAttestations.PendingAsync(
            notice.Id,
            new FixedActiveOperators(signed, pendingOne, pendingTwo),
            attestations,
            CancellationToken.None
        );
        foreach (var userId in new[] { signed, pendingOne, pendingTwo })
            await RequestPendingAttestations.RequestAsync(
                userId,
                notice,
                requestId,
                attestations,
                bus,
                "trace-1",
                CancellationToken.None
            );

        Assert.Equal([pendingOne, pendingTwo], pending);
        var requests = bus.Published.OfType<OperatorAttestationRequestedIntegrationEvent>().ToList();
        Assert.Equal([pendingOne, pendingTwo], requests.Select(request => request.UserId));
        Assert.All(
            requests,
            request =>
            {
                Assert.Equal(PlatformTenant.Id, request.TenantId);
                Assert.Equal(notice.Id, request.NoticeVersionId);
                Assert.Equal(4, request.NoticeVersion);
                Assert.Equal("trace-1", request.CorrelationId);
            }
        );
    }

    [Fact]
    public async Task A_retried_unit_repeats_the_same_event_id()
    {
        var notice = OperatorAttestationTests.Published();
        var bus = new FakeMessageBus();
        var (userId, requestId) = (Guid.NewGuid(), Guid.NewGuid());
        var attestations = new InMemoryOperatorAttestationRepository();

        await RequestPendingAttestations.RequestAsync(userId, notice, requestId, attestations, bus, "t", default);
        await RequestPendingAttestations.RequestAsync(userId, notice, requestId, attestations, bus, "t", default);
        await RequestPendingAttestations.RequestAsync(userId, notice, Guid.NewGuid(), attestations, bus, "t", default);

        var ids = bus.Published.OfType<OperatorAttestationRequestedIntegrationEvent>().Select(e => e.EventId).ToList();
        Assert.Equal(ids[0], ids[1]);
        Assert.NotEqual(ids[0], ids[2]);
    }
}
