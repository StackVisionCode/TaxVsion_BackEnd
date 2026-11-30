using System.Security.Cryptography;
using System.Text;
using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Runs.Queries;

/// <summary>
/// Clave de la caché de la vista previa: oficina, campaña (con su última edición) y la audiencia pedida por quien la
/// pide. La audiencia va resumida en un hash: la clave no lleva correos ni teléfonos.
/// </summary>
public static class AudiencePreviewKey
{
    public static string For(PreviewAudienceQuery query, Campaign campaign)
    {
        var audience = string.Join(
            '|',
            campaign.UpdatedAtUtc.Ticks,
            campaign.Channels,
            campaign.Purpose,
            query.TriggeredByUserId,
            query.CanViewAllCustomers,
            query.IncludeCustomers,
            string.Join(',', (query.ContactListIds ?? []).Order()),
            string.Join(',', (query.CustomerIds ?? []).Order()),
            string.Join(
                ',',
                (query.Manual ?? []).Select(entry => $"{entry.Email}/{entry.PhoneE164}").Order(StringComparer.Ordinal)
            )
        );
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(audience)));
        return $"campaigns:preview:{query.TenantId:N}:{query.CampaignId:N}:{hash}";
    }
}
