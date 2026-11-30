using TaxVision.Connectors.Application.OAuth;

namespace TaxVision.Connectors.Application.Accounts;

public static class ListTenantEmailAccountsHandler
{
    public static async Task<IReadOnlyList<TenantEmailAccountDto>> Handle(
        ListTenantEmailAccountsQuery query,
        ITenantEmailAccountRepository accountRepository,
        IOAuthConnectionRepository connectionRepository,
        IOAuthProviderClientFactory clientFactory,
        IMailboxLimitReader limits,
        CancellationToken ct
    )
    {
        var accounts = await accountRepository.ListVisibleAsync(
            query.TenantId,
            query.CallerUserId,
            query.CanSeeOffice,
            ct
        );
        var overLimit = await OverLimitAsync(query.TenantId, accountRepository, limits, ct);
        return await TenantEmailAccountDtoFactory.CreateAsync(
            accounts,
            connectionRepository,
            clientFactory,
            ct,
            overLimit
        );
    }

    // COM-011: los sobrantes se marcan contra todos los buzones de la oficina; sin tope no se consulta nada más.
    private static async Task<IReadOnlySet<Guid>> OverLimitAsync(
        Guid tenantId,
        ITenantEmailAccountRepository accountRepository,
        IMailboxLimitReader limits,
        CancellationToken ct
    )
    {
        if (await limits.GetLimitAsync(tenantId, ct) is not { } limit)
            return new HashSet<Guid>();
        return MailboxCapacity.OverLimitIds(await accountRepository.ListByTenantAsync(tenantId, ct), limit);
    }
}
