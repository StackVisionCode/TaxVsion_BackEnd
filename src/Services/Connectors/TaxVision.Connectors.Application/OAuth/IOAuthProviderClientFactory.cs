using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Shared;

namespace TaxVision.Connectors.Application.OAuth;

public interface IOAuthProviderClientFactory
{
    /// <summary>Con la app vigente: conexiones nuevas.</summary>
    Result<IOAuthProviderClient> Resolve(ProviderCode providerCode);

    /// <summary>Con la app <paramref name="clientId"/>, la del buzón, aunque ya se haya reemplazado.</summary>
    Task<Result<IOAuthProviderClient>> ResolveAsync(
        ProviderCode providerCode,
        string clientId,
        CancellationToken ct = default
    );
}
