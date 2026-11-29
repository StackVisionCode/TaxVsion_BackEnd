using System.Security.Cryptography;
using Org.BouncyCastle.Asn1;
using Org.BouncyCastle.Asn1.Cms;
using Org.BouncyCastle.Asn1.Ess;
using Org.BouncyCastle.Asn1.Pkcs;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Cms;
using Attribute = Org.BouncyCastle.Asn1.Cms.Attribute;
using AttributeTable = Org.BouncyCastle.Asn1.Cms.AttributeTable;
using BcX509Certificate = Org.BouncyCastle.X509.X509Certificate;

namespace TaxVision.Signature.Infrastructure.Sealing.Pades;

/// <summary>
/// Atributos firmados de PAdES baseline (ETSI EN 319 142-1): <c>content-type</c>, <c>message-digest</c> y
/// <c>signing-certificate-v2</c>. Sin <c>signing-time</c>: la hora declarada va en <c>/M</c>.
/// </summary>
public sealed class PadesSignedAttributes(BcX509Certificate certificate) : CmsAttributeTableGenerator
{
    public AttributeTable GetAttributes(IDictionary<CmsAttributeTableParameter, object> parameters)
    {
        var contentType = (DerObjectIdentifier)parameters[CmsAttributeTableParameter.ContentType];
        var digest = (byte[])parameters[CmsAttributeTableParameter.Digest];

        var vector = new Asn1EncodableVector
        {
            new Attribute(CmsAttributes.ContentType, new DerSet(contentType)),
            new Attribute(CmsAttributes.MessageDigest, new DerSet(new DerOctetString(digest))),
            new Attribute(PkcsObjectIdentifiers.IdAASigningCertificateV2, new DerSet(SigningCertificateV2())),
        };
        return new AttributeTable(vector);
    }

    // ESSCertIDv2 con el SHA-256 del certificado (algoritmo por defecto) y su emisor y número de serie.
    private SigningCertificateV2 SigningCertificateV2()
    {
        var hash = SHA256.HashData(certificate.GetEncoded());
        var issuerSerial = new IssuerSerial(
            new GeneralNames(new GeneralName(certificate.IssuerDN)),
            new DerInteger(certificate.SerialNumber)
        );
        return new SigningCertificateV2([new EssCertIDv2(hash, issuerSerial)]);
    }
}
