using System.Security.Cryptography.X509Certificates;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Cms;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities.Collections;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using BcX509Certificate = Org.BouncyCastle.X509.X509Certificate;
using SysX509Certificate2 = System.Security.Cryptography.X509Certificates.X509Certificate2;

namespace TaxVision.Signature.Infrastructure.Sealing.Pades;

/// <summary>CMS en DER y si lleva sello de tiempo RFC 3161.</summary>
public sealed record CmsSignature(byte[] Der, bool HasTimestamp);

/// <summary>
/// CMS/PKCS#7 detached signer sobre los bytes del <c>/ByteRange</c> del PDF (el
/// <c>messageDigest</c> lo calcula BouncyCastle). Devuelve el blob DER que se escribe
/// dentro del placeholder <c>/Contents</c>.
///
/// <para>
/// Si hay un <see cref="ITimestampAuthorityClient"/> configurado, agrega el token
/// RFC 3161 como <c>unsignedAttribute</c> (id-aa-timeStampToken,
/// OID 1.2.840.113549.1.9.16.2.14) — con eso el PDF pasa de PAdES-B a PAdES-B-T.
/// </para>
/// </summary>
public sealed class PadesCmsSigner
{
    private const string SigningAlgorithm = "SHA256WITHRSA";
    private static readonly DerObjectIdentifier IdAaTimeStampToken = new("1.2.840.113549.1.9.16.2.14");

    private readonly SysX509Certificate2 _certificate;
    private readonly BcX509Certificate _bcCertificate;
    private readonly IReadOnlyList<BcX509Certificate> _chain;
    private readonly AsymmetricKeyParameter _privateKey;
    private readonly ITimestampAuthorityClient? _tsaClient;
    private readonly ILogger<PadesCmsSigner> _logger;

    public PadesCmsSigner(
        IOptions<CmsSignerOptions> options,
        ITimestampAuthorityClient? tsaClient = null,
        ILogger<PadesCmsSigner>? logger = null
    )
    {
        var opt = options.Value;
        var bundle = LoadCertificates(opt);
        _certificate = bundle.Leaf;
        _bcCertificate = new Org.BouncyCastle.X509.X509CertificateParser().ReadCertificate(_certificate.RawData);
        _chain = BuildChain(_bcCertificate, bundle.Others);
        _privateKey = ExtractPrivateKey(_certificate);
        _tsaClient = tsaClient;
        _logger = logger ?? NullLogger<PadesCmsSigner>.Instance;
    }

    /// <summary>
    /// Firma los bytes del ByteRange. Con TSA intenta el sello de tiempo; si no está disponible devuelve el fallo
    /// <see cref="ITimestampAuthorityClient.UnavailableCode"/>, o firma sin él si <paramref name="allowWithoutTimestamp"/>.
    /// </summary>
    public async Task<Result<CmsSignature>> SignAsync(
        ByteRangeContent content,
        bool allowWithoutTimestamp = false,
        CancellationToken ct = default
    )
    {
        ArgumentNullException.ThrowIfNull(content);

        var generator = BuildGenerator();
        var signedData = generator.Generate(content, encapsulate: false);

        if (_tsaClient is null)
            return Result.Success(new CmsSignature(signedData.GetEncoded(Asn1Encodable.Der), false));

        var timestamped = await AddTimestampAttributeAsync(signedData, ct);
        if (timestamped.IsSuccess)
            return Result.Success(new CmsSignature(timestamped.Value, true));
        if (!allowWithoutTimestamp || timestamped.Error.Code != ITimestampAuthorityClient.UnavailableCode)
            return Result.Failure<CmsSignature>(timestamped.Error);

        // Último intento con el TSA caído: se sella B-B y queda registrado (nivel y log).
        _logger.LogWarning(
            "Timestamp authority unavailable on the last attempt; sealing without timestamp (B-B): {Reason}",
            timestamped.Error.Message
        );
        return Result.Success(new CmsSignature(signedData.GetEncoded(Asn1Encodable.Der), false));
    }

    /// <summary>Cadena del certificado de sellado, de la hoja hacia la raíz (lo que va al DSS en B-LT).</summary>
    public IReadOnlyList<BcX509Certificate> Chain => _chain;

    /// <summary>Autofirmado: no hay CA ni revocación que incrustar, así que no hay B-LT.</summary>
    public bool IsSelfIssued => _bcCertificate.SubjectDN.Equivalent(_bcCertificate.IssuerDN);

    /// <summary>Common Name del certificado — util para el read model.</summary>
    public string GetSignerCommonName()
    {
        var subject = _certificate.Subject;
        var cn = subject
            .Split(',')
            .Select(part => part.Trim())
            .FirstOrDefault(part => part.StartsWith("CN=", StringComparison.OrdinalIgnoreCase));
        return string.IsNullOrEmpty(cn) ? subject : cn[3..];
    }

    /// <summary>Metadatos públicos del certificado para el panel "Digital seal" del Certificate of Completion.</summary>
    public Application.Abstractions.Sealing.CertificateSealInfo DescribeCertificate()
    {
        using var pub = _certificate.GetRSAPublicKey();
        var bits = pub?.KeySize ?? 0;
        var friendly = _certificate.SignatureAlgorithm.FriendlyName ?? _certificate.SignatureAlgorithm.Value ?? "RSA";
        var algorithm = bits > 0 ? $"{friendly} ({bits}-bit)" : friendly;
        return new Application.Abstractions.Sealing.CertificateSealInfo(
            Subject: _certificate.Subject,
            Issuer: _certificate.Issuer,
            SerialNumber: _certificate.SerialNumber,
            SignatureAlgorithm: algorithm,
            NotAfterUtc: _certificate.NotAfter.ToUniversalTime()
        );
    }

    // ------------------------------------------------------------------

    private CmsSignedDataGenerator BuildGenerator()
    {
        var generator = new CmsSignedDataGenerator();
        var signerInfoGenerator = new SignerInfoGeneratorBuilder()
            .WithSignedAttributeGenerator(new PadesSignedAttributes(_bcCertificate))
            .Build(new Asn1SignatureFactory(SigningAlgorithm, _privateKey), _bcCertificate);
        generator.AddSignerInfoGenerator(signerInfoGenerator);
        generator.AddCertificates(new SingletonStore(_bcCertificate));
        return generator;
    }

    private async Task<Result<byte[]>> AddTimestampAttributeAsync(CmsSignedData signedData, CancellationToken ct)
    {
        var signerInformationStore = signedData.GetSignerInfos();
        var updatedSigners = new List<SignerInformation>();
        foreach (var signer in signerInformationStore.GetSigners().Cast<SignerInformation>())
        {
            // RFC 3161 § 2.4.1: the TSA is given the SHA-256 hash of the data to be
            // timestamped, not the data itself. For a PAdES-B-T signature-timestamp
            // attribute, that data is the CMS signer's SignatureValue (the raw RSA
            // signature bytes), which for a 2048-bit key is 256 bytes.
            var signatureBytes = signer.GetSignature();
            var signatureDigest = System.Security.Cryptography.SHA256.HashData(signatureBytes);
            var tsResult = await _tsaClient!.RequestTimestampAsync(signatureDigest, ct);
            if (tsResult.IsFailure)
                return Result.Failure<byte[]>(tsResult.Error);

            var attribute = new Org.BouncyCastle.Asn1.Cms.Attribute(
                IdAaTimeStampToken,
                new DerSet(Asn1Object.FromByteArray(tsResult.Value.TokenDer))
            );
            var unsigned = new Org.BouncyCastle.Asn1.Cms.AttributeTable(new DerSet(attribute));
            updatedSigners.Add(SignerInformation.ReplaceUnsignedAttributes(signer, unsigned));
        }

        var replaced = CmsSignedData.ReplaceSigners(signedData, new SignerInformationStore(updatedSigners));
        return Result.Success(replaced.GetEncoded(Asn1Encodable.Der));
    }

    private sealed record CertificateBundle(SysX509Certificate2 Leaf, IReadOnlyList<SysX509Certificate2> Others);

    // La hoja es el certificado con clave privada; el resto del PFX (si trae) son sus intermedios y raíz.
    private static CertificateBundle LoadCertificates(CmsSignerOptions opt)
    {
        var leaf = LoadCertificate(opt);
        var collection = X509CertificateLoader.LoadPkcs12Collection(
            File.ReadAllBytes(opt.CertificatePath),
            opt.CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet
        );
        var others = collection.Where(candidate => candidate.Thumbprint != leaf.Thumbprint).ToList();
        return new CertificateBundle(leaf, others);
    }

    // De la hoja hacia arriba, siguiendo emisor → sujeto; lo que no encadena se descarta.
    private static IReadOnlyList<BcX509Certificate> BuildChain(
        BcX509Certificate leaf,
        IReadOnlyList<SysX509Certificate2> others
    )
    {
        var parser = new Org.BouncyCastle.X509.X509CertificateParser();
        var pool = others.Select(certificate => parser.ReadCertificate(certificate.RawData)).ToList();
        var chain = new List<BcX509Certificate> { leaf };
        var current = leaf;
        while (!current.SubjectDN.Equivalent(current.IssuerDN))
        {
            var issuer = pool.Find(candidate => candidate.SubjectDN.Equivalent(current.IssuerDN));
            if (issuer is null || chain.Contains(issuer))
                break;
            chain.Add(issuer);
            current = issuer;
        }
        return chain;
    }

    private static SysX509Certificate2 LoadCertificate(CmsSignerOptions opt)
    {
        if (string.IsNullOrWhiteSpace(opt.CertificatePath))
            throw new InvalidOperationException("Signature:Sealing:Cms:CertificatePath must be configured.");
        if (!File.Exists(opt.CertificatePath))
            throw new FileNotFoundException($"Certificate PFX not found: {opt.CertificatePath}");
        var raw = File.ReadAllBytes(opt.CertificatePath);
        // Exportable is required because ExtractPrivateKey() below calls rsa.ExportParameters(true)
        // to hand the key to BouncyCastle. Without this flag, Windows CNG loads the key as
        // non-exportable and ExportParameters throws "The requested operation is not supported."
        return X509CertificateLoader.LoadPkcs12(
            raw,
            opt.CertificatePassword,
            X509KeyStorageFlags.EphemeralKeySet | X509KeyStorageFlags.Exportable
        );
    }

    private static AsymmetricKeyParameter ExtractPrivateKey(SysX509Certificate2 cert)
    {
        using var rsa =
            cert.GetRSAPrivateKey()
            ?? throw new InvalidOperationException("The signing certificate does not have an RSA private key.");
        var parameters = rsa.ExportParameters(includePrivateParameters: true);
        return DotNetUtilities.GetRsaKeyPair(parameters).Private;
    }

    private sealed class SingletonStore(BcX509Certificate certificate) : IStore<BcX509Certificate>
    {
        public IEnumerable<BcX509Certificate> EnumerateMatches(ISelector<BcX509Certificate>? selector) =>
            selector is null || selector.Match(certificate) ? new[] { certificate } : [];
    }
}
