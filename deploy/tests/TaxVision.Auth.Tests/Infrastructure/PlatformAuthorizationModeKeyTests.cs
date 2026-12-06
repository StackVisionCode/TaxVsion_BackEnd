using BuildingBlocks.Web.ActorTypeAuthorization;
using TaxVision.Auth.Infrastructure.Security;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>V2-F1-L14: Auth escribe el modo en la misma clave Redis que lee la flota.</summary>
public sealed class PlatformAuthorizationModeKeyTests
{
    [Fact]
    public void Store_and_fleet_reader_use_the_same_key()
    {
        Assert.Equal(PlatformBypassMode.RedisKey, RedisPlatformAuthorizationModeStore.DefaultKey);
    }
}
