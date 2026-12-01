using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>
/// SCR-PC: la oficina elige qué buzón de OFICINA firma sus correos automáticos. Un buzón personal nunca; marcar uno
/// desmarca el anterior y Postmaster se entera por el aviso de conexión.
/// </summary>
public sealed class DefaultSenderTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Only_an_office_mailbox_can_be_the_default()
    {
        var personal = Active("me@office.example", ownerUserId: Guid.NewGuid());

        var result = personal.MarkAsDefaultSender();

        Assert.True(result.IsFailure);
        Assert.Equal("Connectors.DefaultSenderMustBeOfficeMailbox", result.Error.Code);
        Assert.False(personal.IsDefaultSender);
    }

    [Fact]
    public void A_mailbox_that_is_not_active_cannot_be_the_default()
    {
        var account = Active("billing@office.example");
        account.Disconnect(Now);

        Assert.Equal("Connectors.DefaultSenderMustBeOfficeMailbox", account.MarkAsDefaultSender().Error.Code);
    }

    [Fact]
    public async Task Marking_one_clears_the_previous()
    {
        var previous = Active("billing@office.example");
        previous.MarkAsDefaultSender();
        var next = Active("front@office.example");
        var repository = new FakeTenantEmailAccountRepository();
        repository.Accounts.AddRange([previous, next]);
        var bus = new FakeMessageBus();

        var result = await SetDefaultSenderHandler.Handle(
            new SetDefaultSenderCommand(TenantId, next.Id),
            repository,
            new FakeUnitOfWork(),
            bus,
            new FakeCorrelation(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
        Assert.True(next.IsDefaultSender);
        Assert.False(previous.IsDefaultSender);
        var published = bus.Published.OfType<ConnectorsTenantEmailAccountConnectedIntegrationEvent>().ToList();
        Assert.Contains(published, e => e.AccountId == next.Id && e.IsDefaultSender);
        Assert.Contains(published, e => e.AccountId == previous.Id && !e.IsDefaultSender);
    }

    [Fact]
    public async Task Another_offices_mailbox_is_not_found()
    {
        var foreign = TenantEmailAccount
            .Create(Guid.NewGuid(), "x@other.example", ProviderCode.Gmail, Guid.NewGuid(), Now)
            .Value;
        var repository = new FakeTenantEmailAccountRepository();
        repository.Accounts.Add(foreign);

        var result = await SetDefaultSenderHandler.Handle(
            new SetDefaultSenderCommand(TenantId, foreign.Id),
            repository,
            new FakeUnitOfWork(),
            new FakeMessageBus(),
            new FakeCorrelation(),
            CancellationToken.None
        );

        Assert.Equal("TenantEmailAccount.NotFound", result.Error.Code);
    }

    private static TenantEmailAccount Active(string address, Guid? ownerUserId = null)
    {
        var account = TenantEmailAccount
            .Create(TenantId, address, ProviderCode.Gmail, Guid.NewGuid(), Now, ownerUserId: ownerUserId)
            .Value;
        account.MarkConnected(Now);
        account.Activate(Now);
        return account;
    }

    private sealed class FakeCorrelation : BuildingBlocks.Common.ICorrelationContext
    {
        public string CorrelationId => "c";

        public IDisposable Push(string correlationId) => new Noop();

        public void Set(string correlationId) { }

        private sealed class Noop : IDisposable
        {
            public void Dispose() { }
        }
    }
}
