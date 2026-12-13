using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using TaxVision.Notification.Application.Consumers.Signature;

namespace TaxVision.Notification.Tests.Delivery;

// D-64 (SP-38): cuando un firmante queda bloqueado por intentos de PIN o código, la oficina se entera en la campana.
public sealed class SignerLockedOutDeliveryTests
{
    private static readonly Guid SenderId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    [Fact]
    public async Task The_sender_and_the_admins_get_an_in_app_notice_when_the_pin_locks()
    {
        var recorder = DeliveryCase.Recorder();

        await SignerLockedOutConsumer.Handle(
            PinFailed(lockedNow: true),
            recorder.Dispatcher,
            Resolver(),
            recorder.Correlation,
            CancellationToken.None
        );

        var lines = recorder.Lines().Where(l => l.StartsWith("inapp ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains("kind=signature.signer.locked_out", l));
        Assert.All(lines, l => Assert.Contains("method=pin", l));
        Assert.DoesNotContain(recorder.Lines(), l => l.StartsWith("email ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_attempt_that_does_not_lock_sends_nothing()
    {
        var recorder = DeliveryCase.Recorder();

        await SignerLockedOutConsumer.Handle(
            PinFailed(lockedNow: false),
            recorder.Dispatcher,
            Resolver(),
            recorder.Correlation,
            CancellationToken.None
        );

        Assert.Empty(recorder.Lines());
    }

    [Fact]
    public async Task A_code_lockout_is_also_notified()
    {
        var recorder = DeliveryCase.Recorder();

        await SignerLockedOutConsumer.Handle(
            new SignerVerificationFailedIntegrationEvent
            {
                EventId = DeliveryCase.EventId,
                TenantId = DeliveryCase.TenantId,
                OccurredOn = DeliveryCase.OccurredOn,
                CorrelationId = "corr",
                SignatureRequestId = DeliveryCase.ResourceId,
                CreatedByUserId = SenderId,
                SignerId = Guid.NewGuid(),
                Method = "EmailOtp",
                AttemptedAtUtc = DeliveryCase.OccurredOn,
                FailedAttempts = 5,
                LockedUntilUtc = DeliveryCase.OccurredOn.AddMinutes(15),
                LockedNow = true,
            },
            recorder.Dispatcher,
            Resolver(),
            recorder.Correlation,
            CancellationToken.None
        );

        Assert.Contains(
            recorder.Lines(),
            l => l.StartsWith("inapp ", StringComparison.Ordinal) && l.Contains("method=code")
        );
    }

    private static DeliveryCase.PortalResolver Resolver() => new(DeliveryCase.StaffUserId);

    private static SignerPinFailedIntegrationEvent PinFailed(bool lockedNow) =>
        new()
        {
            EventId = DeliveryCase.EventId,
            TenantId = DeliveryCase.TenantId,
            OccurredOn = DeliveryCase.OccurredOn,
            CorrelationId = "corr",
            SignatureRequestId = DeliveryCase.ResourceId,
            CreatedByUserId = SenderId,
            SignerId = Guid.NewGuid(),
            AttemptedAtUtc = DeliveryCase.OccurredOn,
            FailedAttempts = 5,
            LockedUntilUtc = lockedNow ? DeliveryCase.OccurredOn.AddMinutes(15) : null,
            LockedNow = lockedNow,
        };
}
