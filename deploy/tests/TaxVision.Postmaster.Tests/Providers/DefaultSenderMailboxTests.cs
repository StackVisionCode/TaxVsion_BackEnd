using TaxVision.Postmaster.Application.Providers;
using TaxVision.Postmaster.Domain.Projections;
using TaxVision.Postmaster.Infrastructure.Providers.Connectors;

namespace TaxVision.Postmaster.Tests.Providers;

/// <summary>
/// SCR-PC: la oficina elige su buzón de envío. Solo buzones de oficina; si el elegido ya no está, el correo sale por
/// el sistema en vez de cambiar de buzón en silencio.
/// </summary>
public sealed class DefaultSenderMailboxTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime T0 = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Default_mailbox_is_preferred()
    {
        var repository = new FakeConnectedMailboxRepository();
        await repository.AddAsync(Office("billing@office.example", T0, isDefault: true));
        await repository.AddAsync(Office("newer@office.example", T0.AddDays(1)));

        var result = await new ConnectedMailboxResolver(repository).ResolveAsync(TenantId, CancellationToken.None);

        Assert.Equal(MailboxResolutionStatus.Resolved, result.Status);
        Assert.Equal("billing@office.example", result.Provider!.FromAddress);
    }

    [Fact]
    public async Task Personal_mailbox_is_never_used()
    {
        var repository = new FakeConnectedMailboxRepository();
        await repository.AddAsync(
            ConnectedMailbox.ForNewConnection(
                TenantId,
                Guid.NewGuid(),
                "gmail",
                "me@office.example",
                T0,
                Guid.NewGuid()
            )
        );

        var result = await new ConnectedMailboxResolver(repository).ResolveAsync(TenantId, CancellationToken.None);

        Assert.Equal(MailboxResolutionStatus.ProviderNotConfigured, result.Status);
    }

    [Fact]
    public async Task Missing_default_goes_through_the_system()
    {
        var repository = new FakeConnectedMailboxRepository();
        var chosen = Office("billing@office.example", T0, isDefault: true);
        chosen.MarkDisconnected(T0.AddHours(1));
        await repository.AddAsync(chosen);
        await repository.AddAsync(Office("other@office.example", T0.AddDays(1)));

        var result = await new ConnectedMailboxResolver(repository).ResolveAsync(TenantId, CancellationToken.None);

        Assert.Equal(MailboxResolutionStatus.DefaultMailboxMissing, result.Status);
        Assert.Null(result.Provider);
    }

    [Fact]
    public async Task Single_office_mailbox_needs_no_choice()
    {
        var repository = new FakeConnectedMailboxRepository();
        await repository.AddAsync(Office("only@office.example", T0));

        var result = await new ConnectedMailboxResolver(repository).ResolveAsync(TenantId, CancellationToken.None);

        Assert.Equal(MailboxResolutionStatus.Resolved, result.Status);
        Assert.Equal("only@office.example", result.Provider!.FromAddress);
    }

    private static ConnectedMailbox Office(string address, DateTime connectedAt, bool isDefault = false)
    {
        var mailbox = ConnectedMailbox.ForNewConnection(TenantId, Guid.NewGuid(), "gmail", address, connectedAt);
        mailbox.SetDefaultSender(isDefault);
        return mailbox;
    }
}
