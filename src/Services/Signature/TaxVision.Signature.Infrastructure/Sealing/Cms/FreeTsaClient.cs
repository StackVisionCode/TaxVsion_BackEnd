using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cmp;
using Org.BouncyCastle.Asn1.Tsp;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Tsp;
using TaxVision.Signature.Application.Abstractions.Sealing;

namespace TaxVision.Signature.Infrastructure.Sealing.Cms;

public sealed class TsaClientOptions
{
    public const string SectionName = "Signature:Sealing:Tsa";

    /// <summary>URL del TSA compatible RFC 3161. DigiCert solo atiende por HTTP: se exige una cadena de confianza.</summary>
    public string Endpoint { get; set; } = "http://timestamp.digicert.com";

    /// <summary>OID de policy opcional del TSA (algunos requieren uno específico).</summary>
    public string? PolicyOid { get; set; }

    /// <summary>Espera máxima de una respuesta del TSA; pasado el plazo cuenta como no disponible.</summary>
    public int TimeoutSeconds { get; set; } = 15;
}

/// <summary>
/// Cliente RFC 3161 con BouncyCastle + HttpClient. Envía <c>TimeStampReq</c> como
/// <c>application/timestamp-query</c> y parsea <c>TimeStampResp</c>.
///
/// <para>
/// La respuesta se guarda como blob DER — Signature lo embebe en el CMS como
/// <c>unsignedAttribute</c> (id-aa-timeStampToken, OID <c>1.2.840.113549.1.9.16.2.14</c>).
/// </para>
/// </summary>
public sealed class FreeTsaClient(
    HttpClient httpClient,
    IOptions<TsaClientOptions> options,
    ILogger<FreeTsaClient> logger
) : ITimestampAuthorityClient
{
    private const string TimestampRequestMediaType = "application/timestamp-query";
    private const string TimestampResponseMediaType = "application/timestamp-reply";
    private const string TimestampingUsageOid = "1.3.6.1.5.5.7.3.8";

    public async Task<Result<TimestampToken>> RequestTimestampAsync(
        byte[] messageDigest,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(messageDigest);
        if (messageDigest.Length != 32)
            return Result.Failure<TimestampToken>(
                new Error("Signature.Tsa.DigestSize", "Message digest must be 32 bytes (SHA-256).")
            );

        var opt = options.Value;
        var request = BuildTimeStampRequest(messageDigest, opt);
        var responseBytes = await PostAsync(opt.Endpoint, request.GetEncoded(), ct);
        return responseBytes.IsFailure
            ? Result.Failure<TimestampToken>(responseBytes.Error)
            : ParseTimestampResponse(opt.Endpoint, request, responseBytes.Value);
    }

    // ------------------------------------------------------------------
    // Métodos privados: cada uno una responsabilidad
    // ------------------------------------------------------------------

    // Red caída, tiempo agotado o un estado HTTP de error: el TSA no está disponible ahora.
    private async Task<Result<byte[]>> PostAsync(string endpoint, byte[] requestBytes, CancellationToken ct)
    {
        try
        {
            using var content = new ByteArrayContent(requestBytes);
            content.Headers.ContentType = new MediaTypeHeaderValue(TimestampRequestMediaType);
            using var response = await httpClient.PostAsync(endpoint, content, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("TSA {Endpoint} returned HTTP {Status}.", endpoint, (int)response.StatusCode);
                return Unavailable<byte[]>($"TSA HTTP status {(int)response.StatusCode}.");
            }
            if (response.Content.Headers.ContentType?.MediaType != TimestampResponseMediaType)
                logger.LogInformation(
                    "TSA returned unexpected content type {ContentType}; parsing anyway.",
                    response.Content.Headers.ContentType
                );

            return Result.Success(await response.Content.ReadAsByteArrayAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "TSA {Endpoint} could not be reached.", endpoint);
            return Unavailable<byte[]>($"TSA could not be reached: {ex.Message}");
        }
    }

    private static TimeStampRequest BuildTimeStampRequest(byte[] messageDigest, TsaClientOptions opt)
    {
        var nonce = new BigInteger(1, RandomNumberGenerator.GetBytes(16));
        var generator = new TimeStampRequestGenerator();
        // Sin el certificado no se puede comprobar la firma del token.
        generator.SetCertReq(true);
        if (!string.IsNullOrWhiteSpace(opt.PolicyOid))
            generator.SetReqPolicy(opt.PolicyOid);

        return generator.Generate(TspAlgorithms.Sha256, messageDigest, nonce);
    }

    // Validate comprueba el estado, el nonce y el resumen; VerifySigner, quién firmó el token.
    private Result<TimestampToken> ParseTimestampResponse(
        string endpoint,
        TimeStampRequest request,
        byte[] responseBytes
    )
    {
        try
        {
            var response = new TimeStampResponse(responseBytes);
            var statusCode = response.Status;
            if (statusCode != (int)PkiStatus.Granted && statusCode != (int)PkiStatus.GrantedWithMods)
            {
                var reason = response.GetStatusString() ?? "no reason given";
                logger.LogWarning(
                    "TSA {Endpoint} rejected the request (status={Status}): {Reason}",
                    endpoint,
                    statusCode,
                    reason
                );
                return Unavailable<TimestampToken>($"TSA rejected the request (status={statusCode}): {reason}");
            }

            response.Validate(request);
            var token = response.TimeStampToken;
            VerifySigner(token, requireTrustedChain: !IsHttps(endpoint));
            return Result.Success(new TimestampToken(token.GetEncoded(), token.TimeStampInfo.GenTime));
        }
        // La respuesta viene de fuera: cualquier fallo al leerla cuenta como TSA no disponible.
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TSA {Endpoint} returned a response that is not valid.", endpoint);
            return Unavailable<TimestampToken>($"TSA response is not valid for this request: {ex.Message}");
        }
    }

    private static bool IsHttps(string endpoint) => new Uri(endpoint).Scheme == Uri.UriSchemeHttps;

    // Por HTTP nada identifica al servidor: el certificado debe llegar a una raíz de confianza del sistema.
    private static void VerifySigner(TimeStampToken token, bool requireTrustedChain)
    {
        var certificates = token.GetCertificates();
        var signer =
            certificates.EnumerateMatches(token.SignerID).FirstOrDefault()
            ?? throw new TspValidationException("The token does not include its signing certificate.");
        token.Validate(signer);
        if (!requireTrustedChain)
            return;

        using var leaf = X509CertificateLoader.LoadCertificate(signer.GetEncoded());
        using var chain = new X509Chain();
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        chain.ChainPolicy.DisableCertificateDownloads = true;
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid(TimestampingUsageOid));
        foreach (var certificate in certificates.EnumerateMatches(null))
            chain.ChainPolicy.ExtraStore.Add(X509CertificateLoader.LoadCertificate(certificate.GetEncoded()));

        if (!chain.Build(leaf))
            throw new TspValidationException(
                $"The signing certificate is not trusted ({string.Join(", ", chain.ChainStatus.Select(s => s.Status))})."
            );
    }

    private static Result<T> Unavailable<T>(string message) =>
        Result.Failure<T>(new Error(ITimestampAuthorityClient.UnavailableCode, message));
}
