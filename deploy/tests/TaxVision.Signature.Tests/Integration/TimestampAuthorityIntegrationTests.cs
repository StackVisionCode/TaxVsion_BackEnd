using System.Security.Cryptography;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Infrastructure.Sealing.Cms;

namespace TaxVision.Signature.Tests.Integration;

/// <summary>Pide un sello real al TSA por defecto: necesita salida a internet.</summary>
public sealed class TimestampAuthorityIntegrationTests
{
    [Fact]
    public async Task Default_authority_grants_a_trusted_timestamp()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        var client = new FreeTsaClient(
            http,
            Options.Create(new TsaClientOptions()),
            NullLogger<FreeTsaClient>.Instance
        );

        var result = await client.RequestTimestampAsync(SHA256.HashData("signature value"u8.ToArray()));

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        Assert.InRange(result.Value.GenTimeUtc, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
    }
}
