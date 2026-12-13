using System.Reflection;
using BuildingBlocks.Messaging.SignatureIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers.Signature;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Tests.TestDoubles;
using Wolverine;

namespace TaxVision.Notification.Tests;

/// <summary>Si el SMS de firma no sale (STOP), el firmante recibe el aviso por correo.</summary>
public sealed class SignatureSmsFallbackConsumerTests
{
    private const string Phone = "+15550001111";
    private readonly RecordingScheduler _scheduler = new();

    [Fact]
    public async Task An_sms_invitation_is_checked_shortly_after()
    {
        var evt = Invitation("Sms");

        await SignatureSmsFallbackConsumer.Handle(evt, _scheduler);

        var (check, delay) = Assert.Single(_scheduler.Scheduled);
        Assert.Same(evt, check.Source);
        Assert.Equal(TimeSpan.FromMinutes(2), delay);
    }

    [Fact]
    public async Task An_email_invitation_needs_no_check()
    {
        await SignatureSmsFallbackConsumer.Handle(Invitation("Email"), _scheduler);

        Assert.Empty(_scheduler.Scheduled);
    }

    [Fact]
    public void After_a_stop_the_same_invitation_goes_by_email_without_repeating_the_portal_bell()
    {
        var evt = Invitation("Sms") with { MappedCustomerId = Guid.NewGuid() };

        var resent = Assert.IsType<SignerInvitedIntegrationEvent>(
            new SignatureSmsFallbackDue(Phone, 0, Invitation: evt).ByEmail()
        );

        Assert.Equal("Email", resent.PreferredChannel);
        Assert.Equal(evt.PublicToken, resent.PublicToken);
        Assert.Equal(evt.EventId, resent.EventId);
        Assert.Null(resent.MappedCustomerId);
    }

    [Theory]
    [InlineData("suppressed", 0, true)]
    [InlineData("sent", 0, false)]
    [InlineData("sent", 2, false)]
    [InlineData("none", 0, false)]
    [InlineData("none", 2, true)]
    public async Task Only_an_unsent_sms_becomes_an_email(string smsState, int attempt, bool expectsEmail)
    {
        var evt = Invitation("Sms");
        var bus = RecordingBus.Create(out var published);

        await SignatureSmsFallbackConsumer.Handle(
            new SignatureSmsFallbackDue(Phone, attempt, Invitation: evt),
            new OneLog(smsState == "none" ? null : Log(evt, smsState == "suppressed")),
            _scheduler,
            bus,
            new FixedCorrelationContext(),
            NullLogger<SignatureSmsFallbackDue>.Instance,
            CancellationToken.None
        );

        Assert.Equal(expectsEmail ? 1 : 0, published.Count);
        Assert.Equal(!expectsEmail && attempt < 2 ? 1 : 0, _scheduler.Scheduled.Count);
    }

    private static NotificationLog Log(SignerInvitedIntegrationEvent evt, bool suppressed)
    {
        var log = NotificationLog
            .Create(
                evt.TenantId,
                NotificationChannel.Sms,
                NotificationRecipient.ForPhone(Phone).Value,
                SignatureSmsFallbackDue.InvitationKind,
                SignatureSmsFallbackDue.InvitationKind,
                evt.EventId,
                null
            )
            .Value;
        log.MarkSent();
        if (suppressed)
            Assert.True(log.SkipAfterSend("suppressed").IsSuccess);
        return log;
    }

    private static SignerInvitedIntegrationEvent Invitation(string channel) =>
        new()
        {
            TenantId = Guid.NewGuid(),
            SignatureRequestId = Guid.NewGuid(),
            SignerId = Guid.NewGuid(),
            Email = "signer@customer.com",
            FullName = "Ada Lovelace",
            Order = 1,
            Language = "En",
            PhoneE164 = Phone,
            PreferredChannel = channel,
            PublicToken = "secret-token",
            ExpiresAtUtc = DateTime.UtcNow.AddDays(7),
            RevocationEpoch = 0,
            RequiresConsent = false,
            RequiresSequentialSigning = false,
        };

    private sealed class RecordingScheduler : ISignatureSmsFallbackScheduler
    {
        public List<(SignatureSmsFallbackDue Check, TimeSpan Delay)> Scheduled { get; } = [];

        public Task ScheduleAsync(SignatureSmsFallbackDue check, TimeSpan delay)
        {
            Scheduled.Add((check, delay));
            return Task.CompletedTask;
        }
    }

    public class RecordingBus : DispatchProxy
    {
        private readonly List<object> _published = [];

        public static IMessageBus Create(out IReadOnlyList<object> published)
        {
            var proxy = Create<IMessageBus, RecordingBus>();
            published = ((RecordingBus)(object)proxy)._published;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name != nameof(IMessageBus.PublishAsync))
                throw new NotSupportedException(targetMethod.Name);
            _published.Add(args![0]!);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class OneLog(NotificationLog? log) : INotificationLogStatusRepository
    {
        public Task<NotificationLog?> FindAsync(Guid tenantId, Guid logId, CancellationToken ct = default) =>
            Task.FromResult(log);

        public Task<NotificationLog?> FindByRelatedEventAsync(
            Guid tenantId,
            Guid relatedEventId,
            string kind,
            NotificationChannel channel,
            string recipient,
            CancellationToken ct = default
        ) => Task.FromResult(log);
    }
}
