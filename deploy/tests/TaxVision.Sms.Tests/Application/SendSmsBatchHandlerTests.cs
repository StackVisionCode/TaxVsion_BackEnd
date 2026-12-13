using BuildingBlocks.Messaging.SmsIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Sms.Application;
using TaxVision.Sms.Application.Abstractions;
using TaxVision.Sms.Application.Messages.Abstractions;
using TaxVision.Sms.Application.Messages.Commands;
using TaxVision.Sms.Application.Providers;
using TaxVision.Sms.Domain;
using TaxVision.Sms.Domain.Messages;
using TaxVision.Sms.Domain.OptOut;
using TaxVision.Sms.Domain.ValueObjects;
using TaxVision.Sms.Tests.Fakes;

namespace TaxVision.Sms.Tests.Application;

public sealed partial class SendSmsBatchHandlerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Customer = Guid.NewGuid();
    private const string Phone = "+18095551234";
    private const string BatchKey = "req-1";

    private sealed class Harness
    {
        public FakeSmsMessageRepository Messages { get; } = new();
        public FakeSmsOptOutRepository OptOuts { get; } = new();
        public FakeSmsProvider Provider { get; } = new();
        public FakeUnitOfWork UnitOfWork { get; } = new();
        public FakeMessageBus Bus { get; } = new();
        public FakeWalletSpendClient Wallet { get; } = new();
        public SmsOptions Options { get; } = new() { DefaultProvider = "fake", MaxBatchSize = 1000 };

        /// <summary>Cadena de proveedores (failover). Vacía ⇒ solo <see cref="Provider"/>.</summary>
        public List<ISmsProvider> Order { get; } = [];

        /// <summary>Número de códigos (CA-05). Vacío ⇒ sin número aparte.</summary>
        public List<SmsCodeLineRoute> CodeLine { get; } = [];

        public SmsVisibilityOptions Visibility { get; } = new();

        /// <summary>Clientes asignados al remitente; solo se consulta cuando el alcance aplica.</summary>
        public FakeSmsCustomerAssignmentReader Assignments { get; } = new();

        public FakeCustomerContactPolicyRepository ContactPolicies { get; } = new();

        public FakeSmsRateRepository Rates { get; } = new();

        public Harness()
        {
            // Fases 1 y 3: los handlers reales con los mismos fakes (Wolverine los invoca en producción).
            Bus.OnInvoke = async message =>
                message switch
                {
                    ReserveSmsMessageCommand reserve => await ReserveSmsMessageHandler.Handle(
                        reserve,
                        Messages,
                        OptOuts,
                        Rates,
                        UnitOfWork,
                        Bus,
                        CancellationToken.None
                    ),
                    RecordSmsSendResultCommand record => await RecordSmsSendResultHandler.Handle(
                        record,
                        Messages,
                        OptOuts,
                        new FakePendingDeliveryReceiptRepository(),
                        new FakeProcessedWebhookRepository(),
                        UnitOfWork,
                        Bus,
                        CancellationToken.None
                    ),
                    _ => throw new NotSupportedException(message.GetType().Name),
                };
        }

        public Task<BuildingBlocks.Results.Result<SendSmsBatchResponse>> Run(SendSmsBatchCommand command)
        {
            IReadOnlyList<ISmsProvider> order = Order.Count > 0 ? Order : [Provider];
            return SendSmsBatchHandler.Handle(
                command,
                Messages,
                new FakeSmsProviderRouter(order, CodeLine),
                Microsoft.Extensions.Options.Options.Create(Options),
                Microsoft.Extensions.Options.Options.Create(Visibility),
                Assignments,
                ContactPolicies,
                Wallet,
                Bus,
                NullLogger<SendSmsBatchCommand>.Instance,
                CancellationToken.None
            );
        }
    }

    private static SmsSendItemDto Item(
        string to = Phone,
        string message = "hi",
        string? idempotencyKey = "idem-1",
        IReadOnlyList<SmsMediaDto>? media = null
    ) => new(Customer, to, message, media, idempotencyKey, "docs");

    private static SendSmsBatchCommand Batch(params SmsSendItemDto[] items) =>
        new(Tenant, "corr-1", items, ActorUserId: null, CanViewAll: false);

    private static SendSmsBatchCommand ChargedBatch(params SmsSendItemDto[] items) =>
        new(
            Tenant,
            "corr-1",
            items,
            ActorUserId: Guid.NewGuid(),
            CanViewAll: true,
            ChargeWallet: true,
            CallerBearerToken: "bearer-token",
            BatchKey: BatchKey
        );

    /// <summary>Lote enviado por una persona: es el único caso al que se le mide el alcance.</summary>
    private static SendSmsBatchCommand BatchFrom(Guid sender, bool canViewAll, params SmsSendItemDto[] items) =>
        new(Tenant, "corr-1", items, sender, canViewAll);

    // El SMS ya salió: un choque con la conciliación al registrar no puede cortar el lote.
    [Fact]
    public async Task Record_that_loses_a_concurrency_conflict_is_retried_and_the_batch_goes_on()
    {
        var h = new Harness();
        var route = h.Bus.OnInvoke!;
        var conflicts = 0;
        h.Bus.OnInvoke = message =>
            message is RecordSmsSendResultCommand && conflicts++ == 0
                ? throw new BuildingBlocks.Results.ConflictException("Persistence.ConcurrencyConflict", "Simulated.")
                : route(message);

        var result = await h.Run(
            new SendSmsBatchCommand(
                Tenant,
                "corr",
                [
                    new SmsSendItemDto(Guid.NewGuid(), "+18095551234", "uno", null, "key-1", "docs"),
                    new SmsSendItemDto(Guid.NewGuid(), "+18095551235", "dos", null, "key-2", "docs"),
                ],
                ActorUserId: null,
                CanViewAll: false
            )
        );

        Assert.True(result.IsSuccess);
        Assert.All(result.Value.Results, item => Assert.Equal(nameof(SmsMessageStatus.Accepted), item.Status));
    }

    [Fact]
    public async Task Empty_batch_fails()
    {
        var result = await new Harness().Run(Batch());

        Assert.True(result.IsFailure);
        Assert.Equal("sms.emptyBatch", result.Error.Code);
    }

    [Fact]
    public async Task Batch_over_max_size_fails()
    {
        var h = new Harness();
        h.Options.MaxBatchSize = 1;

        var result = await h.Run(Batch(Item(idempotencyKey: "a"), Item(idempotencyKey: "b")));

        Assert.True(result.IsFailure);
        Assert.Equal("sms.batchTooLarge", result.Error.Code);
    }

    [Fact]
    public async Task Happy_path_accepts_persists_and_publishes()
    {
        var h = new Harness();

        var result = await h.Run(Batch(Item()));

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Accepted", item.Status);
        Assert.NotNull(item.ProviderMessageId);
        Assert.Single(h.Messages.Added);
        Assert.Equal(SmsMessageStatus.Accepted, h.Messages.Added[0].Status);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
        Assert.NotNull(h.Bus.LastOfType<SmsMessageAcceptedIntegrationEvent>());
        Assert.Equal(2, h.UnitOfWork.SaveChangesCallCount); // fase 1 (reserva) y fase 3 (resultado)
    }

    [Fact]
    public async Task Sensitive_sms_sends_original_body_but_persists_redacted_body()
    {
        var h = new Harness();
        SmsSendRequest? providerRequest = null;
        h.Provider.SendImpl = request =>
        {
            providerRequest = request;
            return new SmsSendResult(true, "provider-1", null, null);
        };
        var item = new SmsSendItemDto(
            Customer,
            Phone,
            "Your code is 654321",
            Media: null,
            IdempotencyKey: "sensitive-idem",
            SourceContext: "notification:sms:auth.otp_code",
            TemplateKey: "auth.otp_code"
        );

        var result = await h.Run(Batch(item));

        Assert.True(result.IsSuccess);
        Assert.Equal("Your code is 654321", providerRequest?.Body);
        Assert.Equal("[redacted]", Assert.Single(h.Messages.Added).Body);
    }

    [Fact]
    public async Task Charged_batch_reserves_before_sending_and_settles_only_accepted_messages()
    {
        var h = new Harness();

        var result = await h.Run(
            ChargedBatch(Item(idempotencyKey: "accepted"), Item(to: "bad-phone", idempotencyKey: "invalid"))
        );

        Assert.True(result.IsSuccess);
        var reserve = Assert.Single(h.Wallet.Reservations);
        var settle = Assert.Single(h.Wallet.Settlements);
        Assert.Equal(Tenant, reserve.TenantId);
        Assert.Equal(WalletReferenceTypes.IndividualSms, reserve.ReferenceType);
        Assert.Equal(result.Value.BatchId, reserve.ReferenceId);
        Assert.Equal(2, reserve.Units.Sms);
        Assert.Equal("bearer-token", reserve.CallerBearerToken);
        Assert.Equal(reserve.ReferenceId, settle.ReferenceId);
        Assert.Equal(1, settle.ConsumedUnits);
        Assert.Equal("bearer-token", settle.CallerBearerToken);
    }

    private static SendSmsBatchCommand ChargedBy(Guid sender, params SmsSendItemDto[] items) =>
        new(
            Tenant,
            "corr-1",
            items,
            ActorUserId: sender,
            CanViewAll: true,
            ChargeWallet: true,
            CallerBearerToken: "bearer-token",
            BatchKey: BatchKey
        );

    // F2-03 (PW-19): la reserva del Wallet no guarda el nombre del cliente (los operadores la ven).
    [Fact]
    public async Task Charged_single_message_reserves_without_the_client_name_by_the_sender()
    {
        var h = new Harness();
        var sender = Guid.NewGuid();

        await h.Run(ChargedBy(sender, Item() with { RecipientName = "Ana Pérez" }));

        var reserve = Assert.Single(h.Wallet.Reservations);
        Assert.Equal("1 SMS", reserve.Description);
        Assert.Equal(sender, reserve.RequestedByUserId);
    }

    [Fact]
    public async Task Charged_batch_of_several_reserves_as_a_count()
    {
        var h = new Harness();

        await h.Run(
            ChargedBy(
                Guid.NewGuid(),
                Item(idempotencyKey: "a") with
                {
                    RecipientName = "Ana Pérez",
                },
                Item(to: "+18095551235", idempotencyKey: "b") with
                {
                    RecipientName = "Beto Díaz",
                }
            )
        );

        Assert.Equal("2 SMS", Assert.Single(h.Wallet.Reservations).Description);
    }

    // D1: el Wallet nunca guarda teléfonos. Sin un nombre de cliente, la fila dice solo cuántos.
    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("+1 (809) 555-1234")]
    public async Task Charged_single_message_without_a_client_name_reserves_as_one_sms(string? name)
    {
        var h = new Harness();

        await h.Run(ChargedBy(Guid.NewGuid(), Item() with { RecipientName = name }));

        Assert.Equal("1 SMS", Assert.Single(h.Wallet.Reservations).Description);
    }

    [Fact]
    public async Task Wallet_settle_failure_keeps_the_send_and_queues_the_settlement()
    {
        var h = new Harness();
        h.Wallet.SettleFailures.Enqueue(new InvalidOperationException("Wallet settle failed (503)."));

        var result = await h.Run(ChargedBatch(Item()));

        Assert.True(result.IsSuccess);
        Assert.Equal(nameof(SmsMessageStatus.Accepted), Assert.Single(result.Value.Results).Status);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
        // Sin el bearer: la sesión vence y un token no se guarda en la cola.
        Assert.Equal(
            new SettleSmsBatchCommand(Tenant, result.Value.BatchId),
            Assert.Single(h.Bus.Published.OfType<SettleSmsBatchCommand>())
        );
    }

    [Fact]
    public async Task Cancelled_settle_queues_the_settlement()
    {
        var h = new Harness();
        h.Wallet.SettleFailures.Enqueue(new OperationCanceledException());

        var result = await h.Run(ChargedBatch(Item()));

        Assert.True(result.IsSuccess);
        Assert.Single(h.Bus.Published.OfType<SettleSmsBatchCommand>());
    }

    [Fact]
    public async Task Settled_batch_queues_nothing()
    {
        var h = new Harness();

        await h.Run(ChargedBatch(Item()));

        Assert.Single(h.Wallet.Settlements);
        Assert.Empty(h.Bus.Published.OfType<SettleSmsBatchCommand>());
    }

    [Fact]
    public async Task Insufficient_wallet_balance_rejects_the_batch_without_sending()
    {
        var h = new Harness();
        h.Wallet.ReserveResult = new WalletReserveResult(
            Reachable: true,
            Authorized: false,
            CostMicros: 50_000,
            AvailableMicros: 10_000,
            DeficitMicros: 40_000,
            Currency: "USD"
        );

        var result = await h.Run(ChargedBatch(Item()));

        Assert.True(result.IsFailure);
        Assert.Equal(SmsErrors.InsufficientFunds(40_000, "USD").Code, result.Error.Code);
        Assert.Single(h.Wallet.Reservations);
        Assert.Empty(h.Wallet.Settlements);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
        Assert.Empty(h.Messages.Added);
        Assert.Equal(0, h.UnitOfWork.SaveChangesCallCount);
    }

    [Fact]
    // PW-28: congelado por TaxOffix no es "falta saldo".
    public async Task A_frozen_wallet_says_so_instead_of_asking_for_money()
    {
        var h = new Harness();
        h.Wallet.ReserveResult = new WalletReserveResult(true, false, 50_000, 90_000, 0, "USD", WalletFrozen: true);

        var result = await h.Run(ChargedBatch(Item()));

        Assert.Equal(SmsErrors.WalletFrozen, result.Error);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
    }

    [Fact]
    public async Task Opted_out_recipient_is_suppressed_and_not_sent()
    {
        var h = new Harness();
        var optOut = SmsOptOut.CreateSubscribed(Tenant, Customer, PhoneE164.Create(Phone).Value, DateTime.UtcNow);
        optOut.OptOut("STOP", DateTime.UtcNow);
        h.OptOuts.Seed(optOut);

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Suppressed", item.Status);
        Assert.Equal(0, h.Provider.SendAsyncCallCount); // never dispatched
        Assert.NotNull(h.Bus.LastOfType<SmsMessageSuppressedIntegrationEvent>());
    }

    [Fact]
    public async Task Opted_out_number_under_another_customer_is_suppressed()
    {
        var h = new Harness();
        var otherCustomer = Guid.NewGuid();
        var optOut = SmsOptOut.CreateSubscribed(Tenant, otherCustomer, PhoneE164.Create(Phone).Value, DateTime.UtcNow);
        optOut.OptOut("STOP", DateTime.UtcNow);
        h.OptOuts.Seed(optOut);

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Suppressed", item.Status);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
        Assert.NotNull(h.Bus.LastOfType<SmsMessageSuppressedIntegrationEvent>());
        Assert.Equal(Customer, Assert.Single(h.Messages.Added).CustomerId); // auditoría con el cliente del envío
    }

    [Fact]
    public async Task ProviderReportsRecipientOptedOut_SuppressesAndRecordsOptOut()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider
        {
            Code = "p1",
            SendImpl = _ => new SmsSendResult(false, null, SmsSendFailure.RecipientOptedOut, "unsubscribed"),
        };
        var secondary = new FakeSmsProvider { Code = "p2" };
        h.Order.Add(primary);
        h.Order.Add(secondary);

        var result = await h.Run(ChargedBatch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Suppressed", item.Status);
        Assert.Equal(0, secondary.SendAsyncCallCount); // sin failover a un número dado de baja
        Assert.Equal(0, Assert.Single(h.Wallet.Settlements).ConsumedUnits);
        Assert.NotNull(h.Bus.LastOfType<SmsMessageSuppressedIntegrationEvent>());
        var optOut = Assert.Single(h.OptOuts.Added);
        Assert.True(optOut.IsOptedOut);
        Assert.Equal("carrier", optOut.LastKeyword);
        Assert.Equal(Phone, optOut.PhoneE164);
    }

    [Fact]
    public async Task Existing_idempotency_key_returns_existing_without_resending()
    {
        var h = new Harness();
        var existing = SmsMessage
            .Create(
                Tenant,
                Customer,
                PhoneE164.Create(Phone).Value,
                SmsBody.Create("hi").Value,
                "idem-1",
                "corr-old",
                Guid.NewGuid(),
                "fake",
                "docs",
                [],
                DateTime.UtcNow
            )
            .Value;
        h.Messages.SeedForIdempotency(existing);

        var result = await h.Run(Batch(Item(idempotencyKey: "idem-1")));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal(existing.Id, item.MessageId);
        Assert.Equal(0, h.Provider.SendAsyncCallCount); // not resent
        Assert.Empty(h.Messages.Added); // nothing new persisted
        Assert.True(item.Reused);
    }

    [Fact]
    public async Task Media_not_supported_fails_explicitly_without_sending()
    {
        var h = new Harness();
        h.Provider.Capabilities = h.Provider.Capabilities with { SupportsMedia = false };
        var media = new List<SmsMediaDto> { new("https://x/y.pdf", "application/pdf", "y.pdf", 100) };

        var result = await h.Run(Batch(Item(media: media)));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Failed", item.Status);
        Assert.Equal(SmsErrors.MediaNotSupported.Code, item.ErrorCode);
        Assert.Equal(0, h.Provider.SendAsyncCallCount); // never degraded to text
        Assert.NotNull(h.Bus.LastOfType<SmsMessageFailedIntegrationEvent>());
    }

    [Fact]
    public async Task Invalid_destination_fails_the_item_but_not_the_batch()
    {
        var h = new Harness();

        var result = await h.Run(Batch(Item(to: "not-a-phone")));

        Assert.True(result.IsSuccess);
        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Failed", item.Status);
        Assert.Equal(SmsErrors.InvalidDestination.Code, item.ErrorCode);
        Assert.Null(item.MessageId);
    }

    [Fact]
    public async Task Provider_rejection_marks_failed_and_publishes_failed_event()
    {
        var h = new Harness();
        h.Provider.SendImpl = _ => new SmsSendResult(false, null, "providerRejected", "carrier down");

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Failed", item.Status);
        Assert.Equal("providerRejected", item.ErrorCode);
        Assert.NotNull(h.Bus.LastOfType<SmsMessageFailedIntegrationEvent>());
    }

    [Fact]
    public async Task Partial_success_returns_independent_per_item_results()
    {
        var h = new Harness();

        var result = await h.Run(
            Batch(Item(to: Phone, idempotencyKey: "ok"), Item(to: "bad-phone", idempotencyKey: "bad"))
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Value.Results.Count);
        Assert.Equal("Accepted", result.Value.Results[0].Status);
        Assert.Equal("Failed", result.Value.Results[1].Status);
        Assert.Equal(SmsErrors.InvalidDestination.Code, result.Value.Results[1].ErrorCode);
        // Both share the batch + correlation.
        Assert.All(result.Value.Results, _ => Assert.Equal("corr-1", result.Value.CorrelationId));
    }

    // ─────────── Failover de plataforma ───────────

    [Fact]
    public async Task Fails_over_to_secondary_when_primary_rejects()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider
        {
            Code = "p1",
            SendImpl = _ => new SmsSendResult(false, null, "providerRejected", "down"),
        };
        var secondary = new FakeSmsProvider { Code = "p2" }; // default: accepts
        h.Order.Add(primary);
        h.Order.Add(secondary);

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Accepted", item.Status);
        Assert.Equal(1, primary.SendAsyncCallCount);
        Assert.Equal(1, secondary.SendAsyncCallCount);
        Assert.Equal("p2", h.Messages.Added[0].ProviderCode); // recorded the provider that actually sent
    }

    [Fact]
    public async Task Marks_failed_with_last_error_when_all_providers_reject()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider
        {
            Code = "p1",
            SendImpl = _ => new SmsSendResult(false, null, "providerRejected", "x"),
        };
        var secondary = new FakeSmsProvider
        {
            Code = "p2",
            SendImpl = _ => new SmsSendResult(false, null, "providerUnavailable", "y"),
        };
        h.Order.Add(primary);
        h.Order.Add(secondary);

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Failed", item.Status);
        Assert.Equal("providerUnavailable", item.ErrorCode); // last provider's error
        Assert.Equal(1, primary.SendAsyncCallCount);
        Assert.Equal(1, secondary.SendAsyncCallCount);
    }

    [Fact]
    public async Task Does_not_call_secondary_when_primary_accepts()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider { Code = "p1" }; // accepts
        var secondary = new FakeSmsProvider { Code = "p2" };
        h.Order.Add(primary);
        h.Order.Add(secondary);

        var result = await h.Run(Batch(Item()));

        Assert.Equal("Accepted", Assert.Single(result.Value.Results).Status);
        Assert.Equal(1, primary.SendAsyncCallCount);
        Assert.Equal(0, secondary.SendAsyncCallCount); // no wasted call
        Assert.Equal("p1", h.Messages.Added[0].ProviderCode);
    }

    [Fact]
    public async Task Fails_over_when_primary_cannot_carry_media()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider
        {
            Code = "p1",
            Capabilities = FakeSmsProvider.FullCapabilities() with { SupportsMedia = false },
        };
        var secondary = new FakeSmsProvider { Code = "p2" }; // supports media (default)
        h.Order.Add(primary);
        h.Order.Add(secondary);
        var media = new List<SmsMediaDto> { new("https://x/y.pdf", "application/pdf", "y.pdf", 100) };

        var result = await h.Run(Batch(Item(media: media)));

        Assert.Equal("Accepted", Assert.Single(result.Value.Results).Status);
        Assert.Equal(0, primary.SendAsyncCallCount); // media invalid for p1 → skipped, never sent as text
        Assert.Equal(1, secondary.SendAsyncCallCount);
        Assert.Equal("p2", h.Messages.Added[0].ProviderCode);
    }

    // ─────────── Resultado desconocido y reintentos (SMS-02 / SMS-03) ───────────

    private const string OutcomeUnknownCode = "sms.providerOutcomeUnknown";

    [Fact]
    public async Task Timeout_after_request_does_not_fail_over_to_secondary()
    {
        var h = new Harness();
        var primary = new FakeSmsProvider
        {
            Code = "p1",
            SendImpl = _ => new SmsSendResult(false, null, OutcomeUnknownCode, "timeout"),
        };
        var secondary = new FakeSmsProvider { Code = "p2" };
        h.Order.Add(primary);
        h.Order.Add(secondary);

        var result = await h.Run(Batch(Item()));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal(0, secondary.SendAsyncCallCount); // sin failover: podría haber salido
        Assert.Equal("OutcomeUnknown", item.Status);
        Assert.Equal(OutcomeUnknownCode, item.ErrorCode);
    }

    [Fact]
    public async Task ProviderTimeout_LeavesOutcomeUnknownAndKeepsUnitReserved()
    {
        var h = new Harness();
        h.Provider.SendImpl = _ => new SmsSendResult(false, null, OutcomeUnknownCode, "timeout");

        var result = await h.Run(ChargedBatch(Item()));

        Assert.Equal("OutcomeUnknown", Assert.Single(result.Value.Results).Status);
        Assert.Equal("OutcomeUnknown", Assert.Single(h.Messages.Added).Status.ToString());
        Assert.Single(h.Wallet.Reservations);
        Assert.Empty(h.Wallet.Settlements); // la reserva sigue abierta hasta que el proveedor confirme
        Assert.Null(h.Bus.LastOfType<SmsMessageFailedIntegrationEvent>());
    }

    [Fact]
    public async Task Retry_with_pending_reservation_does_not_resend()
    {
        var h = new Harness();
        var pending = SmsMessage
            .Create(
                Tenant,
                Customer,
                PhoneE164.Create(Phone).Value,
                SmsBody.Create("hi").Value,
                "idem-1",
                "corr-1",
                SendSmsBatchHandler.BatchIdFor(Tenant, BatchKey),
                "fake",
                "docs",
                [],
                DateTime.UtcNow,
                walletCharged: true
            )
            .Value;
        pending.MarkSendAttempted(DateTime.UtcNow);
        h.Messages.SeedForIdempotency(pending);

        var result = await h.Run(ChargedBatch(Item(idempotencyKey: "idem-1")));

        var item = Assert.Single(result.Value.Results);
        Assert.Equal("Pending", item.Status); // en curso en el primer intento
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
        Assert.Empty(h.Wallet.Settlements); // liquida el primer intento; este no libera la reserva compartida
    }

    [Fact]
    public async Task Charged_batch_retry_reuses_the_same_wallet_reference()
    {
        var h = new Harness();
        var command = ChargedBatch(Item());

        await h.Run(command);
        await h.Run(command);

        Assert.Equal(2, h.Wallet.Reservations.Count);
        Assert.Equal(h.Wallet.Reservations[0].ReferenceId, h.Wallet.Reservations[1].ReferenceId);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
    }

    [Fact]
    public async Task Existing_message_is_not_counted_when_settling_the_wallet()
    {
        var h = new Harness();
        var existing = SmsMessage
            .Create(
                Tenant,
                Customer,
                PhoneE164.Create(Phone).Value,
                SmsBody.Create("hi").Value,
                "idem-1",
                "corr-old",
                Guid.NewGuid(),
                "fake",
                "docs",
                [],
                DateTime.UtcNow
            )
            .Value;
        existing.MarkAccepted("prov-old", DateTime.UtcNow);
        h.Messages.SeedForIdempotency(existing);

        var result = await h.Run(ChargedBatch(Item(idempotencyKey: "idem-1")));

        Assert.Equal("Accepted", Assert.Single(result.Value.Results).Status);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
        Assert.Equal(0, Assert.Single(h.Wallet.Settlements).ConsumedUnits);
    }

    // ---------- A1: visibilidad por asignación ----------

    [Fact]
    public async Task A_preparer_cannot_text_a_customer_that_is_not_his()
    {
        var h = new Harness();
        h.Visibility.Enabled = true;

        var result = await h.Run(BatchFrom(Guid.NewGuid(), canViewAll: false, Item()));

        Assert.True(result.IsSuccess);
        var only = Assert.Single(result.Value.Results);
        Assert.Equal(SmsErrors.CustomerNotAssigned.Code, only.ErrorCode);
        Assert.Null(only.MessageId);
        Assert.Empty(h.Messages.Added);
    }

    [Fact]
    public async Task A_preparer_texts_his_own_customer()
    {
        var h = new Harness();
        h.Visibility.Enabled = true;
        h.Assignments.Assigned.Add(Customer);

        var result = await h.Run(BatchFrom(Guid.NewGuid(), canViewAll: false, Item()));

        Assert.True(result.IsSuccess);
        Assert.NotEqual(SmsErrors.CustomerNotAssigned.Code, Assert.Single(result.Value.Results).ErrorCode);
    }

    [Fact]
    public async Task View_all_lifts_the_scope_and_costs_no_query()
    {
        var h = new Harness();
        h.Visibility.Enabled = true;

        var result = await h.Run(BatchFrom(Guid.NewGuid(), canViewAll: true, Item()));

        Assert.True(result.IsSuccess);
        Assert.NotEqual(SmsErrors.CustomerNotAssigned.Code, Assert.Single(result.Value.Results).ErrorCode);
        Assert.False(h.Assignments.WasAsked);
    }

    [Fact]
    public async Task A_service_caller_is_never_scoped()
    {
        var h = new Harness();
        h.Visibility.Enabled = true;

        // ActorUserId null = M2M: la campaña ya resolvió su audiencia.
        var result = await h.Run(Batch(Item()));

        Assert.True(result.IsSuccess);
        Assert.NotEqual(SmsErrors.CustomerNotAssigned.Code, Assert.Single(result.Value.Results).ErrorCode);
        Assert.False(h.Assignments.WasAsked);
    }

    [Fact]
    public async Task With_the_flag_off_nothing_changes()
    {
        var h = new Harness();
        h.Visibility.Enabled = false;

        var result = await h.Run(BatchFrom(Guid.NewGuid(), canViewAll: false, Item()));

        Assert.True(result.IsSuccess);
        Assert.NotEqual(SmsErrors.CustomerNotAssigned.Code, Assert.Single(result.Value.Results).ErrorCode);
        Assert.False(h.Assignments.WasAsked);
    }

    // Política de contacto del cliente (SMS-16): se filtra antes de reservar en el Wallet.
    private static readonly Guid OtherCustomer = Guid.NewGuid();
    private const string OtherPhone = "+18095559876";

    private static SendSmsBatchCommand PolicyBatch(bool charged, params SmsSendItemDto[] items) =>
        new(
            Tenant,
            "corr-1",
            items,
            ActorUserId: Guid.NewGuid(),
            CanViewAll: true,
            ChargeWallet: charged,
            CallerBearerToken: charged ? "bearer-token" : null,
            BatchKey: charged ? BatchKey : null,
            EnforceContactPolicy: true
        );

    [Fact]
    public async Task Customer_with_sms_disabled_is_suppressed_and_not_charged()
    {
        var h = new Harness();
        h.ContactPolicies.SmsDisabled(Tenant, Customer);

        var result = await h.Run(
            PolicyBatch(
                charged: true,
                Item(idempotencyKey: "blocked"),
                new SmsSendItemDto(OtherCustomer, OtherPhone, "hi", null, "allowed", "docs")
            )
        );

        Assert.True(result.IsSuccess);
        var blocked = result.Value.Results.Single(r => r.CustomerId == Customer);
        Assert.Equal("Suppressed", blocked.Status);
        Assert.Equal(SmsMessage.ContactPolicySuppressionCode, blocked.ErrorCode);
        Assert.NotNull(blocked.MessageId);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
        Assert.Equal(1, Assert.Single(h.Wallet.Reservations).Units.Sms);
        Assert.Equal(1, Assert.Single(h.Wallet.Settlements).ConsumedUnits);
        Assert.Single(h.Bus.Published.OfType<SmsMessageSuppressedIntegrationEvent>());
    }

    [Fact]
    public async Task Batch_with_every_customer_disabled_reserves_nothing()
    {
        var h = new Harness();
        h.ContactPolicies.SmsDisabled(Tenant, Customer);

        var result = await h.Run(PolicyBatch(charged: true, Item()));

        Assert.True(result.IsSuccess);
        Assert.Equal("Suppressed", Assert.Single(result.Value.Results).Status);
        Assert.Empty(h.Wallet.Reservations);
        Assert.Empty(h.Wallet.Settlements);
        Assert.Equal(0, h.Provider.SendAsyncCallCount);
    }

    [Fact]
    public async Task Transactional_send_ignores_the_contact_policy()
    {
        // OTP y avisos de firma: Notification ya decidió; Sms no los vuelve a filtrar.
        var h = new Harness();
        h.ContactPolicies.SmsDisabled(Tenant, Customer);

        var result = await h.Run(Batch(Item()));

        Assert.Equal("Accepted", Assert.Single(result.Value.Results).Status);
        Assert.Equal(1, h.Provider.SendAsyncCallCount);
    }
}
