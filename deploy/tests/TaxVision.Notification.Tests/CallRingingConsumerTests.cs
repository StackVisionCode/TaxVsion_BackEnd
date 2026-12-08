using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using TaxVision.Notification.Application.Consumers.Communication;

namespace TaxVision.Notification.Tests;

/// <summary>Qué evento de llamada hace sonar el teléfono y cuál lo apaga.</summary>
public sealed class CallRingingConsumerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid CallId = Guid.NewGuid();
    private static readonly Guid CallerId = Guid.NewGuid();
    private static readonly Guid CalleeId = Guid.NewGuid();
    private static readonly DateTime Now = DateTime.UtcNow;

    [Fact]
    public void A_started_call_rings_and_sends_the_normal_notice_apart()
    {
        var (ring, notice) = CallRingingConsumer.Handle(Started(), TimeProvider.System);

        Assert.Equal(CallId, ring!.Call.CallId);
        Assert.Equal(CallId, notice!.Call.CallId);
        Assert.Equal(TenantId, ring.TenantId);
    }

    [Fact]
    public void A_call_that_no_longer_rings_sends_nothing()
    {
        var expired = Started() with { RingExpiresAtUtc = Now.AddSeconds(-5) };
        var legacy = Started() with { RingingAtUtc = Now.AddSeconds(-50), RingExpiresAtUtc = null };

        Assert.Equal((null, null), CallRingingConsumer.Handle(expired, TimeProvider.System));
        Assert.Equal((null, null), CallRingingConsumer.Handle(legacy, TimeProvider.System));
    }

    // Antes se descartaba a los 45 s aunque la oficina dejara sonar más.
    [Fact]
    public void The_office_ring_time_decides_until_when_it_rings()
    {
        var longRing = Started() with { RingingAtUtc = Now.AddSeconds(-100), RingExpiresAtUtc = Now.AddSeconds(80) };

        Assert.NotNull(CallRingingConsumer.Handle(longRing, TimeProvider.System).Item1);
    }

    [Fact]
    public void Accepting_stops_the_ring() =>
        Assert.Equal(
            CallStopReasons.Accepted,
            CallRingingConsumer
                .Handle(
                    new CallAcceptedIntegrationEvent
                    {
                        TenantId = TenantId,
                        CallId = CallId,
                        CallerUserId = CallerId,
                        CalleeUserId = CalleeId,
                        Kind = "Audio",
                        AcceptedAtUtc = Now,
                    }
                )!
                .Reason
        );

    [Theory]
    [InlineData("Rejected", "rejected")]
    [InlineData("Cancelled", "cancelled")]
    [InlineData("Hangup", null)]
    [InlineData("Missed", null)]
    [InlineData("IceFailed", null)]
    public void Only_an_unanswered_end_stops_the_ring(string endReason, string? expected) =>
        Assert.Equal(
            expected,
            CallRingingConsumer
                .Handle(
                    new CallEndedIntegrationEvent
                    {
                        TenantId = TenantId,
                        CallId = CallId,
                        CallerUserId = CallerId,
                        CalleeUserId = CalleeId,
                        Kind = "Audio",
                        EndReason = endReason,
                        EndedAtUtc = Now,
                    }
                )
                ?.Reason
        );

    // Cancelar publica call.ended y call.missed: solo uno apaga el timbre.
    [Theory]
    [InlineData(null, "missed")]
    [InlineData("Timeout", "missed")]
    [InlineData("Cancelled", null)]
    public void A_cancelled_call_is_not_stopped_twice(string? reason, string? expected) =>
        Assert.Equal(
            expected,
            CallRingingConsumer
                .Handle(
                    new CallMissedIntegrationEvent
                    {
                        TenantId = TenantId,
                        CallId = CallId,
                        CallerUserId = CallerId,
                        CalleeUserId = CalleeId,
                        Kind = "Audio",
                        RingingAtUtc = Now,
                        MissedAtUtc = Now,
                        Reason = reason,
                    }
                )
                ?.Reason
        );

    private static CallStartedIntegrationEvent Started() =>
        new()
        {
            TenantId = TenantId,
            CallId = CallId,
            CallerUserId = CallerId,
            CalleeUserId = CalleeId,
            Kind = "Audio",
            RingingAtUtc = Now,
            RingExpiresAtUtc = Now.AddSeconds(60),
        };
}
