using System.Security.Cryptography;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Tsp;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using Behavior = TaxVision.Signature.Tests.Sealing.TestTimestampAuthority.Behavior;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Cliente RFC 3161: todo fallo del TSA es transitorio (el sellado se reintenta) y la respuesta se valida contra la
/// petición (nonce y resumen) y contra la firma de su certificado, no solo su estado.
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

    [Fact]
    public void Default_authority_is_digicert() =>
        Assert.Equal("http://timestamp.digicert.com", new TsaClientOptions().Endpoint);

    [Fact]
    public async Task Response_with_a_forged_signature_is_rejected() =>
        Assert.Equal(UnavailableCode, (await RequestAsync(Behavior.ForgedSignature)).Error.Code);

    [Fact]
    public async Task Plain_http_requires_a_publicly_trusted_certificate()
    {
        var result = await RequestAsync(Behavior.Grant, endpoint: "http://tsa.test/tsr");

        Assert.True(result.IsFailure);
        Assert.Equal(UnavailableCode, result.Error.Code);
    }

    [Fact]
    public async Task Rejection_is_logged_with_the_reason_given_by_the_authority()
    {
        var logger = new RecordingLogger();

        var result = await RequestAsync(Behavior.Reject, logger);

        Assert.Contains("unavailable", result.Error.Message);
        Assert.Contains(logger.Warnings, warning => warning.Contains("tsa.test") && warning.Contains("unavailable"));
    }

    [Fact]
    public async Task Invalid_response_is_logged()
    {
        var logger = new RecordingLogger();

        await RequestAsync(Behavior.WrongNonce, logger);

        Assert.Contains(logger.Warnings, warning => warning.Contains("tsa.test"));
    }

    private static Task<Result<TimestampToken>> RequestAsync(
        Behavior behavior,
        RecordingLogger? logger = null,
        string endpoint = "https://tsa.test/tsr"
    )
    {
        var client = new FreeTsaClient(
            new TestTimestampAuthority(behavior).Client(),
            Options.Create(new TsaClientOptions { Endpoint = endpoint }),
            logger ?? new RecordingLogger()
        );
        return client.RequestTimestampAsync(Digest);
    }

    private sealed class RecordingLogger : ILogger<FreeTsaClient>
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter
        )
        {
            if (logLevel == LogLevel.Warning)
                Warnings.Add(formatter(state, exception));
        }
    }
}
