using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Sellador PAdES con un certificado desechable: se genera en la prueba, se escribe en una carpeta temporal y se
/// borra al terminar. Autofirmado por defecto; con <c>crlUrl</c>, emitido por una CA de prueba cuyo certificado
/// apunta a esa CRL. Sin red real y sin base.
/// </summary>
public sealed class ThrowawaySealer : IDisposable
{
    private readonly string _folder;

    public ThrowawaySealer(
        ITimestampAuthorityClient? tsa = null,
        LongTermValidationEnricher? longTermValidation = null,
        string? crlUrl = null
    )
    {
        _folder = Path.Combine(Path.GetTempPath(), "sig-seal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        var pfxPath = Path.Combine(_folder, "seal.pfx");
        var password = Guid.NewGuid().ToString("N");
        File.WriteAllBytes(pfxPath, crlUrl is null ? SelfSigned(password) : CaIssued(password, crlUrl));

        CmsSigner = new PadesCmsSigner(
            Options.Create(new CmsSignerOptions { CertificatePath = pfxPath, CertificatePassword = password }),
            tsa
        );
        var padesOptions = new PadesOptions();
        Sealer = new PadesBSealer(
            Options.Create(padesOptions),
            new IncrementalSignatureAppender(padesOptions),
            CmsSigner,
            NullLogger<PadesBSealer>.Instance,
            longTermValidation
        );
    }

    public byte[] CertificateDer { get; private set; } = [];

    /// <summary>CRL vacía firmada por la CA de prueba (solo con <c>crlUrl</c>).</summary>
    public byte[]? Crl { get; private set; }

    public PadesCmsSigner CmsSigner { get; }

    public PadesBSealer Sealer { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Carpeta temporal: si Windows la retiene, la limpia el sistema.
        }
    }

    private byte[] SelfSigned(string password)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=Throwaway Seal Test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1)
        );
        CertificateDer = certificate.RawData;
        return certificate.Export(X509ContentType.Pfx, password);
    }

    // CA de prueba → certificado de sellado con punto de distribución de CRL; el PFX lleva los dos.
    private byte[] CaIssued(string password, string crlUrl)
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest(
            "CN=Throwaway Test CA",
            caKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true)
        );
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var ca = caRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest(
            "CN=Throwaway CA Seal",
            leafKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );
        leafRequest.CertificateExtensions.Add(
            CertificateRevocationListBuilder.BuildCrlDistributionPointExtension([crlUrl])
        );
        leafRequest.CertificateExtensions.Add(
            X509AuthorityKeyIdentifierExtension.CreateFromCertificate(
                ca,
                includeKeyIdentifier: true,
                includeIssuerAndSerial: false
            )
        );
        using var issued = leafRequest.Create(
            ca,
            DateTimeOffset.UtcNow.AddMinutes(-5),
            DateTimeOffset.UtcNow.AddDays(1),
            [1, 2, 3, 4]
        );
        using var leaf = issued.CopyWithPrivateKey(leafKey);
        CertificateDer = leaf.RawData;
        Crl = new CertificateRevocationListBuilder().Build(
            ca,
            1,
            DateTimeOffset.UtcNow.AddDays(7),
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1
        );

        var bundle = new X509Certificate2Collection { leaf, X509CertificateLoader.LoadCertificate(ca.RawData) };
        return bundle.Export(X509ContentType.Pfx, password)!;
    }
}
