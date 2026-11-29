using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Signature.Application.Abstractions.Sealing;
using TaxVision.Signature.Infrastructure.Sealing.Cms;
using TaxVision.Signature.Infrastructure.Sealing.Pades;

namespace TaxVision.Signature.Tests.Sealing;

/// <summary>
/// Sellador PAdES con un certificado autofirmado desechable: se genera en la prueba, se escribe en una carpeta
/// temporal y se borra al terminar. Sin TSA, sin red y sin base.
/// </summary>
public sealed class ThrowawaySealer : IDisposable
{
    private readonly string _folder;

    public ThrowawaySealer(ITimestampAuthorityClient? tsa = null)
    {
        _folder = Path.Combine(Path.GetTempPath(), "sig-seal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_folder);
        var pfxPath = Path.Combine(_folder, "seal.pfx");
        var password = Guid.NewGuid().ToString("N");
        using (var rsa = RSA.Create(2048))
        {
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
            File.WriteAllBytes(pfxPath, certificate.Export(X509ContentType.Pfx, password));
            CertificateDer = certificate.RawData;
        }

        CmsSigner = new PadesCmsSigner(
            Options.Create(new CmsSignerOptions { CertificatePath = pfxPath, CertificatePassword = password }),
            tsa
        );
        var padesOptions = new PadesOptions();
        Sealer = new PadesBSealer(
            Options.Create(padesOptions),
            new IncrementalSignatureAppender(padesOptions),
            CmsSigner,
            NullLogger<PadesBSealer>.Instance
        );
    }

    public byte[] CertificateDer { get; }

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
}
