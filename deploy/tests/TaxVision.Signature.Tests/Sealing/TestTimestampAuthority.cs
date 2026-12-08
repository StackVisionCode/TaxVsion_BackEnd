using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1.Cmp;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Tsp;
using Org.BouncyCastle.Utilities.Collections;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// TSA RFC 3161 de prueba, sin red: responde como el servidor real o como uno roto (HTTP de error, rechazo, nonce o
/// resumen que no corresponden, firma alterada, red caída).
/// </summary>
public sealed class TestTimestampAuthority : HttpMessageHandler
{
    public enum Behavior
    {
        Grant,
        HttpError,
        Reject,
        WrongNonce,
        WrongImprint,
        ForgedSignature,
        Unreachable,
    }

    private readonly TimeStampTokenGenerator _tokens;

    public TestTimestampAuthority(Behavior behavior = Behavior.Grant)
    {
        Mode = behavior;
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=Test TSA", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.8")], critical: true)
        );
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1)
        );
        var bcCertificate = new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(certificate.RawData);
        var key = DotNetUtilities.GetRsaKeyPair(rsa.ExportParameters(includePrivateParameters: true)).Private;
        _tokens = new TimeStampTokenGenerator(key, bcCertificate, TspAlgorithms.Sha256, "1.2.3.4.1");
        _tokens.SetCertificates(CollectionUtilities.CreateStore(new[] { bcCertificate }));
    }

    public Behavior Mode { get; set; }

    public int Calls { get; private set; }

    public HttpClient Client() => new(this);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Calls++;
        if (Mode == Behavior.Unreachable)
            throw new HttpRequestException("Connection refused.");
        if (Mode == Behavior.HttpError)
            return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);

        var timestampRequest = new TimeStampRequest(await request.Content!.ReadAsByteArrayAsync(ct));
        var answered = Mode switch
        {
            Behavior.WrongNonce => Rebuild(timestampRequest.GetMessageImprintDigest(), BigInteger.ValueOf(42)),
            Behavior.WrongImprint => Rebuild(new byte[32], timestampRequest.Nonce),
            _ => timestampRequest,
        };
        var generator = new TimeStampResponseGenerator(_tokens, TspAlgorithms.Allowed);
        var response =
            Mode == Behavior.Reject
                ? generator.GenerateFailResponse(PkiStatus.Rejection, PkiFailureInfo.SystemFailure, "unavailable")
                : generator.Generate(answered, BigInteger.ValueOf(Calls), DateTime.UtcNow);

        var bytes = response.GetEncoded();
        // El último byte de la respuesta pertenece a la firma del token.
        if (Mode == Behavior.ForgedSignature)
            bytes[^1] ^= 0xFF;

        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
    }

    private static TimeStampRequest Rebuild(byte[] imprint, BigInteger nonce)
    {
        var generator = new TimeStampRequestGenerator();
        generator.SetCertReq(true);
        return generator.Generate(TspAlgorithms.Sha256, imprint, nonce);
    }
}
