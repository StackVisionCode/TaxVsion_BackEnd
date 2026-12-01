using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Messages;
using TaxVision.Connectors.Application.Providers;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Sending;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Messages;

/// <summary>
/// SCR-PC: el mismo pedido de Postmaster (misma clave) nunca sale dos veces por el buzón, y los automáticos respetan
/// el tope diario del buzón (por defecto 500) para no dejar a la oficina sin poder escribir a mano.
/// </summary>
public sealed class SendMessageIdempotencyTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Same_key_returns_the_first_result_without_calling_the_provider()
    {
        var setup = new Setup();

        var first = await setup.SendAsync("pm-1");
        var second = await setup.SendAsync("pm-1");

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.Single(setup.Client.Calls);
        Assert.Equal(first.Value.ProviderMessageId, second.Value.ProviderMessageId);
    }

    [Fact]
    public async Task Request_without_a_key_behaves_as_today()
    {
        var setup = new Setup();

        await setup.SendAsync(key: null);
        await setup.SendAsync(key: null);

        Assert.Equal(2, setup.Client.Calls.Count);
        Assert.Empty(setup.Receipts.Items);
    }

    [Fact]
    public async Task A_reserved_key_without_result_is_never_sent_again()
    {
        // El primer intento llamó al proveedor y no dejó resultado: pudo haber salido.
        var setup = new Setup();
        setup.Receipts.Items.Add(OutboundSendReceipt.Reserve(TenantId, setup.Account.Id, "pm-1", true, Now).Value);

        var result = await setup.SendAsync("pm-1");

        Assert.True(result.IsFailure);
        Assert.Equal("SendMessageHandler.DuplicateInProgress", result.Error.Code);
        Assert.Empty(setup.Client.Calls);
    }

    [Fact]
    public async Task A_failed_attempt_can_be_tried_again()
    {
        var setup = new Setup();
        setup.Client.ThrowOnSend = new OutboundEmailSendException(SendFailureReason.TransientProviderError, "502");
        await setup.SendAsync("pm-1");
        setup.Client.ThrowOnSend = null;

        var retry = await setup.SendAsync("pm-1");

        Assert.True(retry.IsSuccess);
        Assert.Equal(2, setup.Client.Calls.Count);
    }

    [Fact]
    public async Task Daily_cap_stops_automated_sends_but_not_manual_ones()
    {
        var setup = new Setup { Cap = 2 };
        await setup.SendAsync("pm-1");
        await setup.SendAsync("pm-2");

        var overCap = await setup.SendAsync("pm-3");
        var manual = await setup.SendAsync("pm-4", automated: false);

        Assert.Equal("SendMessageHandler.DailyCapReached", overCap.Error.Code);
        Assert.True(manual.IsSuccess);
        Assert.Equal(3, setup.Client.Calls.Count);
    }

    private sealed class Setup
    {
        public Setup()
        {
            Account = TenantEmailAccount
                .Create(TenantId, "office@gmail.com", ProviderCode.Gmail, Guid.NewGuid(), Now, "Office")
                .Value;
            Account.MarkConnected(Now);
            Account.Activate(Now);
            Accounts.Accounts.Add(Account);
        }

        public TenantEmailAccount Account { get; }
        public FakeTenantEmailAccountRepository Accounts { get; } = new();
        public FakeOutboundEmailProviderClient Client { get; } = new(ProviderCode.Gmail);
        public FakeOutboundSendReceiptRepository Receipts { get; } = new();
        public int Cap { get; init; } = 500;

        public Task<Result<SendMessageResult>> SendAsync(string? key, bool automated = true) =>
            SendMessageHandler.Handle(
                new SendMessageCommand(
                    TenantId,
                    Account.Id,
                    new OutboundMessage(
                        "Subject",
                        "<p>Html</p>",
                        "Text",
                        ["to@example.com"],
                        [],
                        [],
                        null,
                        null,
                        null,
                        null
                    ),
                    key,
                    automated
                ),
                Accounts,
                new FakeOutboundEmailProviderClientFactory(Client),
                new FakeSendRateLimiter(),
                new FakeProviderConnectionAuditLogRepository(),
                new FakeUnitOfWork(),
                CancellationToken.None,
                Receipts,
                new FixedCap(Cap)
            );
    }

    private sealed class FixedCap(int cap) : IAutomatedSendCapReader
    {
        public Task<int> GetDailyCapAsync(CancellationToken ct) => Task.FromResult(cap);
    }
}
