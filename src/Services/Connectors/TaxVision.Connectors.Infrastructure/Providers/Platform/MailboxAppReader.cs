using BuildingBlocks.Results;
using TaxVision.Connectors.Application.Accounts;
using TaxVision.Connectors.Application.Platform.Providers;

namespace TaxVision.Connectors.Infrastructure.Providers.Platform;

/// <summary>La app con la que se conectó un buzón.</summary>
public interface IMailboxAppReader
{
    Task<Result<MailAppCredentials>> ForAccountAsync(Guid accountId, CancellationToken ct);
}

public sealed class MailboxAppReader(IOAuthConnectionRepository connections, IMailProviderApps apps) : IMailboxAppReader
{
    public async Task<Result<MailAppCredentials>> ForAccountAsync(Guid accountId, CancellationToken ct)
    {
        var connection = await connections.GetByAccountIdReadOnlyAsync(accountId, ct);
        return connection.IsFailure
            ? Result.Failure<MailAppCredentials>(connection.Error)
            : await apps.FindAsync(connection.Value.ProviderCode, connection.Value.ClientId, ct);
    }
}
