using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Sms.Application.Messages.Abstractions;
using TaxVision.Sms.Application.Messages.Commands;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Application.Webhooks.Commands;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

// PW-18 (D-39): un SMS que el proveedor aceptó y después no entregó vuelve al saldo.
public sealed class RefundUndeliveredSmsTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task An_accepted_message_that_fails_asks_the_wallet_for_its_unit_back()
    {
        var message = NewMessage();
        message.MarkAccepted("prov-1", Now);
        var messages = new FakeSmsMessageRepository();
        messages.SeedForProviderMessageId(message);
        var provider = new FakeSmsProvider
        {
            DeliveryUpdate = new SmsDeliveryUpdate(
                "prov-1",
                "dlr",
                SmsCanonicalStatus.Undeliverable,
                "30003",
                "unreachable"
            ),
        };
        var bus = new FakeMessageBus();

        await ProcessDeliveryReceiptHandler.Handle(
            new ProcessDeliveryReceiptCommand("fake", "{}", "sig"),
            new FakeSmsAdapterFactory(provider),
            new FakeSmsWebhookSecrets(),
            new FakeProcessedWebhookRepository(),
            new FakePendingDeliveryReceiptRepository(),
            messages,
            new FakeUnitOfWork(),
            bus,
            NullLogger<ProcessDeliveryReceiptCommand>.Instance,
            CancellationToken.None
        );

        var refund = Assert.Single(bus.Published.OfType<RefundUndeliveredSmsCommand>());
        Assert.Equal(message.Id, refund.MessageId);
        Assert.Equal(message.BatchId, refund.BatchId);
        Assert.Equal(message.FailedAtUtc, refund.LostAtUtc);
    }

    [Fact]
    public async Task Before_the_batch_is_settled_it_tries_again_later()
    {
        var wallet = new FakeWalletRefundClient(WalletRefundOutcome.NotSettledYet);
        var bus = new FakeMessageBus();

        await RefundUndeliveredSmsHandler.Handle(
            Command(attempt: 1),
            wallet,
            bus,
            NullLogger<RefundUndeliveredSmsCommand>.Instance,
            CancellationToken.None
        );

        Assert.Equal(2, Assert.Single(bus.Published.OfType<RefundUndeliveredSmsCommand>()).Attempt);
    }

    [Fact]
    public async Task It_stops_trying_once_refunded_or_after_the_last_attempt()
    {
        var bus = new FakeMessageBus();

        await RefundUndeliveredSmsHandler.Handle(
            Command(1),
            new FakeWalletRefundClient(WalletRefundOutcome.Refunded),
            bus,
            NullLogger<RefundUndeliveredSmsCommand>.Instance,
            CancellationToken.None
        );
        await RefundUndeliveredSmsHandler.Handle(
            Command(RefundUndeliveredSmsHandler.MaxAttempts),
            new FakeWalletRefundClient(WalletRefundOutcome.NotSettledYet),
            bus,
            NullLogger<RefundUndeliveredSmsCommand>.Instance,
            CancellationToken.None
        );

        Assert.Empty(bus.Published);
    }

    private static RefundUndeliveredSmsCommand Command(int attempt) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now, attempt);

    private static SmsMessage NewMessage() =>
        SmsMessage
            .Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                PhoneE164.Create("+18095551234").Value,
                SmsBody.Create("hi").Value,
                "idem",
                "corr",
                Guid.NewGuid(),
                "fake",
                null,
                [],
                Now
            )
            .Value;

    private sealed class FakeWalletRefundClient(WalletRefundOutcome outcome) : IWalletRefundClient
    {
        public Task<WalletRefundOutcome> RefundUnitAsync(
            Guid tenantId,
            string referenceType,
            Guid referenceId,
            Guid unitId,
            DateTime lostAtUtc,
            CancellationToken ct = default
        ) => Task.FromResult(outcome);
    }
}
