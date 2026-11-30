using System.Security.Cryptography;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Tsp;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using Behavior = TaxVision.Signature.Tests.Sealing.TestTimestampAuthority.Behavior;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Cliente RFC 3161: todo fallo del TSA es transitorio (el sellado se reintenta) y la respuesta se valida contra la
/// petición (nonce y resumen), no solo su estado.
/// </summary>
public sealed class FreeTsaClientTests
{
    private const string UnavailableCode = "Signature.Tsa.Unavailable";
    private static readonly byte[] Digest = SHA256.HashData("signature value"u8.ToArray());

    [Fact]
    public async Task Http_error_is_a_transient_failure() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.HttpError)).Error.Code);

    [Fact]
    public async Task Rejection_status_is_a_transient_failure() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.Reject)).Error.Code);

    [Fact]
    public async Task Unreachable_tsa_is_a_transient_failure_instead_of_an_exception() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.Unreachable)).Error.Code);

    [Fact]
    public async Task Response_with_a_different_nonce_is_rejected() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.WrongNonce)).Error.Code);

    [Fact]
    public async Task Response_with_a_different_imprint_is_rejected() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.WrongImprint)).Error.Code);

    [Fact]
    public async Task Granted_response_yields_the_token_for_the_digest()
    {
        var result = await RequestAsync(Behavior.Grant);

        Assert.True(result.IsSuccess);
        var token = new TimeStampToken(new Org.BouncyCastle.Cms.CmsSignedData(result.Value.TokenDer));
        Assert.Equal(Digest, token.TimeStampInfo.GetMessageImprintDigest());
    }

    private static Task<Result<TimestampToken>> RequestAsync(Behavior behavior)
    {
        var client = new FreeTsaClient(
            new TestTimestampAuthority(behavior).Client(),
            Options.Create(new TsaClientOptions { Endpoint = "https://tsa.test/tsr" }),
            NullLogger<FreeTsaClient>.Instance
        );
        return client.RequestTimestampAsync(Digest);
    }
}
