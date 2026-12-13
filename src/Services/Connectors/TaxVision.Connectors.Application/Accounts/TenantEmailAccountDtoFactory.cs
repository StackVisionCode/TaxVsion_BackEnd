using TaxVision.Connectors.Application.OAuth;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts;

/// <summary>Arma el DTO de cuenta con los permisos que le faltan a su conexión OAuth activa.</summary>
internal static class TenantEmailAccountDtoFactory
{
    public static async Task<IReadOnlyList<TenantEmailAccountDto>> CreateAsync(
        IReadOnlyList<TenantEmailAccount> accounts,
        IOAuthConnectionRepository connectionRepository,
        IOAuthProviderClientFactory clientFactory,
        CancellationToken ct,
        IReadOnlySet<Guid>? overLimit = null
    )
    {
        if (accounts.Count == 0)
            return [];

        var grants = await connectionRepository.ListActiveGrantsByAccountIdsAsync(
            accounts.Select(a => a.Id).ToList(),
            ct
        );
        return accounts
            .Select(a =>
                ToDto(a, MissingScopes(a, grants, clientFactory)) with
                {
                    OverLimit = overLimit?.Contains(a.Id) == true,
                }
            )
            .ToList();
    }

    // IMAP o sin conexión activa: no hay grant que ampliar.
    private static IReadOnlyList<string> MissingScopes(
        TenantEmailAccount account,
        IReadOnlyDictionary<Guid, ActiveOAuthGrant> grants,
        IOAuthProviderClientFactory clientFactory
    )
    {
        if (!grants.TryGetValue(account.Id, out var grant))
            return [];

        var client = clientFactory.Resolve(account.ProviderCode);
        if (client.IsFailure)
            return [];
        // Conectado con una app reemplazada: sigue funcionando, pero a la app nueva no le ha dado ningún permiso.
        var granted = grant.ClientId == client.Value.ClientId ? grant.Scope : string.Empty;
        return OAuthScopeSet.Parse(granted).Missing(OAuthScopeSet.Parse(client.Value.ConfiguredScope));
    }

    private static TenantEmailAccountDto ToDto(TenantEmailAccount a, IReadOnlyList<string> missingScopes) =>
        new(
            a.Id,
            a.EmailAddress,
            a.ProviderCode.ToString(),
            a.DisplayName,
            a.Status.ToString(),
            a.ConnectedAtUtc,
            a.CreatedAtUtc,
            a.OwnerUserId,
            a.IsOffice,
            missingScopes,
            a.NeedsReview,
            a.ReviewReason,
            a.ReviewRequiredAtUtc,
            IsDefaultSender: a.IsDefaultSender
        );
}
