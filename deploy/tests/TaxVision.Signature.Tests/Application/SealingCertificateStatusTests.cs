using BuildingBlocks.Results;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Application.Platform;

namespace TaxVision.Signature.Tests.Application;

/// <summary>Estado del sellado para la consola: caducidad del certificado y respuesta de la TSA.</summary>
public sealed class SealingCertificateStatusTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Reports_expiry()
    {
        var notAfter = Now.UtcDateTime.AddDays(20);
        var sealer = new DescribingSealer(
            new CertificateSealInfo("CN=Seal", "CN=Issuer", "01AB", "SHA256withRSA", notAfter)
        );

        var status = await GetSealingStatusHandler.Handle(
            new GetSealingStatusQuery(),
            sealer,
            new FixedTsa(Result.Success(new TimestampToken([1], Now.UtcDateTime))),
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.True(status.Certificate.Configured);
        Assert.Equal(notAfter, status.Certificate.NotAfterUtc);
        Assert.Equal(20, status.Certificate.DaysUntilExpiry);
        Assert.False(status.Certificate.Expired);
        Assert.True(status.Tsa.Reachable);
        Assert.Null(status.Tsa.ErrorCode);
    }

    [Fact]
    public async Task Reports_expired_certificate_and_unavailable_tsa()
    {
        var sealer = new DescribingSealer(
            new CertificateSealInfo("CN=Seal", "CN=Issuer", "01AB", "SHA256withRSA", Now.UtcDateTime.AddDays(-1))
        );

        var status = await GetSealingStatusHandler.Handle(
            new GetSealingStatusQuery(),
            sealer,
            new FixedTsa(
                Result.Failure<TimestampToken>(
                    new Error(ITimestampAuthorityClient.UnavailableCode, "TSA could not be reached: host down")
                )
            ),
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.True(status.Certificate.Expired);
        Assert.False(status.Tsa.Reachable);
        // Solo el código: el mensaje puede llevar detalles de red.
        Assert.Equal(ITimestampAuthorityClient.UnavailableCode, status.Tsa.ErrorCode);
    }

    [Fact]
    public async Task Reports_missing_certificate()
    {
        var status = await GetSealingStatusHandler.Handle(
            new GetSealingStatusQuery(),
            new DescribingSealer(null),
            new FixedTsa(Result.Success(new TimestampToken([1], Now.UtcDateTime))),
            new FixedClock(Now),
            CancellationToken.None
        );

        Assert.False(status.Certificate.Configured);
        Assert.Null(status.Certificate.NotAfterUtc);
        Assert.Null(status.Certificate.DaysUntilExpiry);
    }

    private sealed class DescribingSealer(CertificateSealInfo? info) : IDocumentSealingEngine
    {
        public SealingResult Seal(SealingRequest request) => throw new NotSupportedException();

        public CertificateSealInfo? DescribeSealCertificate() => info;
    }

    private sealed class FixedTsa(Result<TimestampToken> result) : ITimestampAuthorityClient
    {
        public Task<Result<TimestampToken>> RequestTimestampAsync(byte[] messageDigest, CancellationToken ct = default)
        {
            Assert.Equal(32, messageDigest.Length);
            return Task.FromResult(result);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
