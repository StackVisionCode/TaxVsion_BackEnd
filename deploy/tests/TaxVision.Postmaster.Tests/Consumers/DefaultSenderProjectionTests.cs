using BuildingBlocks.Messaging.ConnectorsIntegrationEvents;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Postmaster.Application.Projections.ConnectorsEvents;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Tests.Providers;

namespace TaxVision.Postmaster.Tests.Consumers;

/// <summary>El aviso de conexión lleva si el buzón es el de envío; marcar uno desmarca el anterior de la oficina.</summary>
public sealed class DefaultSenderProjectionTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Marking_a_default_clears_the_previous_one()
    {
        var repository = new FakeConnectedMailboxRepository();
        var previous = ConnectedMailbox.ForNewConnection(TenantId, Guid.NewGuid(), "gmail", "a@office.example", T0);
        previous.SetDefaultSender(true);
        await repository.AddAsync(previous);
        var next = ConnectedMailbox.ForNewConnection(TenantId, Guid.NewGuid(), "gmail", "b@office.example", T0);
        await repository.AddAsync(next);

        await HandleAsync(repository, Connected(next.AccountId, "b@office.example", isDefault: true));

        Assert.True(next.IsDefaultSender);
        Assert.False(previous.IsDefaultSender);
    }

    [Fact]
    public async Task An_old_event_without_the_field_does_not_mark_anything()
    {
        var repository = new FakeConnectedMailboxRepository();
        var account = Guid.NewGuid();

        await HandleAsync(repository, Connected(account, "a@office.example", isDefault: false));

        Assert.False((await repository.GetByAccountIdAsync(TenantId, account))!.IsDefaultSender);
    }

    private static ConnectorsTenantEmailAccountConnectedIntegrationEvent Connected(
        Guid accountId,
        string address,
        bool isDefault
    ) =>
        new()
        {
            TenantId = TenantId,
            CorrelationId = "c",
            AccountId = accountId,
            EmailAddress = address,
            ProviderCode = "gmail",
            ConnectedAtUtc = T0,
            IsOffice = true,
            IsDefaultSender = isDefault,
        };

    private static Task HandleAsync(
        FakeConnectedMailboxRepository repository,
        ConnectorsTenantEmailAccountConnectedIntegrationEvent evt
    ) =>
        TenantEmailAccountConnectedConsumer.Handle(
            evt,
            repository,
            new FakeUnitOfWork(),
            new FakeCorrelationContext(),
            NullLogger<ConnectedMailbox>.Instance,
            CancellationToken.None
        );
}
