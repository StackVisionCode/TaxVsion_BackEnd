using BuildingBlocks.Infrastructure.Security;
using BuildingBlocks.Security;
using Microsoft.Extensions.Options;

namespace TaxVision.Gateway.PlatformSystem;

/// <summary>Token M2M del Gateway (cliente <c>Gateway:PlatformSystem:ClientId</c>), con caché hasta 30 s antes de vencer.</summary>
public sealed class GatewayServiceTokenAcquirer(
    IHttpClientFactory httpClients,
    IOptions<PlatformSystemOptions> options,
    ILogger<GatewayServiceTokenAcquirer> logger
) : IServiceTokenAcquirer
{
    public const string HttpClientName = "platform-system-auth";

    private readonly ExpiringValueCache<Guid, string> _cache = new(TimeSpan.FromSeconds(30));

    public async Task<string?> GetTokenAsync(Guid tenantId, CancellationToken ct = default)
    {
        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.ClientId) || string.IsNullOrWhiteSpace(settings.ClientSecret))
        {
            logger.LogWarning(
                "Gateway:PlatformSystem has no service client; the system endpoints can't reach services."
            );
            return null;
        }

        try
        {
            return await _cache.GetOrCreateAsync(
                tenantId,
                async innerCt =>
                {
                    var grant = await httpClients
                        .CreateClient(HttpClientName)
                        .RequestServiceTokenAsync(settings.ClientId, settings.ClientSecret, tenantId, innerCt);
                    return (grant.AccessToken, grant.ExpiresAtUtc);
                },
                ct
            );
        }
        catch (ServiceTokenAcquisitionException ex)
        {
            logger.LogWarning(ex, "The Gateway could not get a service token.");
            return null;
        }
    }
}
