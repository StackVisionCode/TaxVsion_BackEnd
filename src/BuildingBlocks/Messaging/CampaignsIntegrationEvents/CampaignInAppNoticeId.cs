using System.Security.Cryptography;
using System.Text;

namespace BuildingBlocks.Messaging.CampaignsIntegrationEvents;

/// <summary>
/// Id del aviso In-App de una campaña para un cliente: UUID v5 (RFC 4122) de <c>RunId|CustomerId|InApp</c>. Campaigns
/// lo usa en el enlace del Push y Notification como <c>SourceEventId</c> de la bandeja, así un reintento nunca crea
/// dos avisos. No depende del <c>DispatchId</c>, que cambia con el intento.
/// </summary>
public static class CampaignInAppNoticeId
{
    // Namespace fijo: cambiarlo rompe los enlaces de los Push ya enviados.
    private static readonly Guid Namespace = new("3b1f5a7e-9c2d-4e8b-a6f1-0d4c7e2b9a53");

    public static Guid For(Guid runId, Guid customerId)
    {
        var name = Encoding.UTF8.GetBytes($"{runId:D}|{customerId:D}|InApp");
        var input = new byte[16 + name.Length];
        Namespace.TryWriteBytes(input, bigEndian: true, out _);
        name.CopyTo(input, 16);

        var hash = SHA1.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
