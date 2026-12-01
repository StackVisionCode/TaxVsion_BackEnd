using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Providers;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.Messages;

/// <summary>
/// SCR-PC: busca en los enviados del buzón un Message-ID que Postmaster dejó sin confirmar. Solo lectura; la cuenta
/// tiene que ser de la oficina del pedido. Un proveedor que no se puede buscar responde <c>Unsupported</c>.
/// </summary>
public static class LookupSentMessageHandler
{
    public static async Task<Result<SentMessageLookupResult>> Handle(
        LookupSentMessageQuery query,
        ITenantEmailAccountRepository accounts,
        IOutboundEmailProviderClientFactory clients,
        CancellationToken ct
    )
    {
        var account = await accounts.GetByIdAsync(query.AccountId, ct);
        if (account.IsFailure || account.Value.TenantId != query.TenantId)
            return Result.Failure<SentMessageLookupResult>(
                new Error("TenantEmailAccount.NotFound", "The mailbox was not found.")
            );
        if (string.IsNullOrWhiteSpace(query.InternetMessageId))
            return Result.Failure<SentMessageLookupResult>(
                new Error("LookupSentMessage.MessageIdRequired", "The Message-ID is required.")
            );

        var client = clients.Resolve(account.Value.ProviderCode);
        if (client.IsFailure || client.Value is not ISentMessageLookupClient lookup)
            return Result.Success(new SentMessageLookupResult(SentMessageLookupOutcome.Unsupported));

        return Result.Success(new SentMessageLookupResult(await SearchAsync(lookup, account.Value, query, ct)));
    }

    private static async Task<SentMessageLookupOutcome> SearchAsync(
        ISentMessageLookupClient lookup,
        Domain.Accounts.TenantEmailAccount account,
        LookupSentMessageQuery query,
        CancellationToken ct
    )
    {
        try
        {
            var found = await lookup.SentMessageExistsAsync(account.Id, account.TenantId, query.InternetMessageId, ct);
            return found ? SentMessageLookupOutcome.Found : SentMessageLookupOutcome.NotFound;
        }
        catch (EmailProviderException)
        {
            return SentMessageLookupOutcome.Unavailable;
        }
    }
}
