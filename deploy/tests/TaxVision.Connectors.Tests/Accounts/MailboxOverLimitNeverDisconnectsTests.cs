using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Domain.Accounts;
using TaxVision.Connectors.Domain.Shared;
using TaxVision.Connectors.Tests.OAuth;

namespace TaxVision.Connectors.Tests.Accounts;

/// <summary>COM-011: bajar el tope marca los buzones sobrantes y nunca desconecta ni pausa ninguno.</summary>
public sealed class MailboxOverLimitNeverDisconnectsTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Lowering_the_limit_marks_the_newest_mailbox_and_keeps_all_of_them_active()
    {
        var tenantId = Guid.NewGuid();
        var repository = new FakeTenantEmailAccountRepository();
        var older = Active(tenantId, "older@gmail.com", Now.AddDays(-2));
        var newer = Active(tenantId, "newer@gmail.com", Now.AddDays(-1));
        repository.Accounts.AddRange([older, newer]);

        var list = await ListAsync(repository, tenantId, new FakeMailboxLimitReader(1));

        Assert.False(list.Single(a => a.Id == older.Id).OverLimit);
        Assert.True(list.Single(a => a.Id == newer.Id).OverLimit);
        Assert.All(repository.Accounts, a => Assert.Equal(TenantEmailAccountStatus.Active, a.Status));
    }

    [Fact]
    public async Task Without_a_limit_no_mailbox_is_marked()
    {
        var tenantId = Guid.NewGuid();
        var repository = new FakeTenantEmailAccountRepository();
        repository.Accounts.Add(Active(tenantId, "office@gmail.com", Now));

        var list = await ListAsync(repository, tenantId, new FakeMailboxLimitReader(null));

        Assert.False(Assert.Single(list).OverLimit);
    }

    private static Task<IReadOnlyList<TenantEmailAccountDto>> ListAsync(
        FakeTenantEmailAccountRepository repository,
        Guid tenantId,
        IMailboxLimitReader limits
    ) =>
        ListTenantEmailAccountsHandler.Handle(
            new ListTenantEmailAccountsQuery(tenantId, Guid.NewGuid()),
            repository,
            new FakeOAuthConnectionRepository(),
            new FakeOAuthProviderClientFactory(new FakeOAuthProviderClient(ProviderCode.Gmail)),
            limits,
            CancellationToken.None
        );

    private static TenantEmailAccount Active(Guid tenantId, string email, DateTime at)
    {
        var account = TenantEmailAccount.Create(tenantId, email, ProviderCode.Gmail, Guid.NewGuid(), at).Value;
        account.MarkConnected(at);
        account.Activate(at);
        return account;
    }
}
