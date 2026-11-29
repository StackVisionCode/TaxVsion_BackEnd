using TaxVision.Campaigns.Domain.Campaigns;

namespace TaxVision.Campaigns.Application.Campaigns;

/// <summary>DTO de salida de una campaña — nunca se devuelve el aggregate al Api.</summary>
public sealed record CampaignSenderSelectionResponse(string Channel, Guid SenderProfileId);

/// <summary>
/// Contenido por canal expuesto al Api (Email: Subject+Body · Push: Title+Body · SMS: Body · In-App: Title+Body con
/// caducidad en días y botón opcional).
/// </summary>
public sealed record CampaignContentResponse(
    string Channel,
    string? Subject,
    string? Title,
    string Body,
    int? InAppExpiresAfterDays = null,
    string? InAppAction = null
);

public sealed record CampaignResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    Guid CreatedByUserId,
    IReadOnlyList<string> Channels,
    string? Subject,
    string Message,
    string Status,
    IReadOnlyList<CampaignSenderSelectionResponse> Senders,
    IReadOnlyList<CampaignContentResponse> Contents,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    // OfficeUpdate | Promotion; null en campañas anteriores (el CRM pide elegirlo).
    string? Purpose = null
)
{
    public static CampaignResponse From(Campaign campaign) =>
        new(
            campaign.Id,
            campaign.TenantId,
            campaign.Name,
            campaign.CreatedByUserId,
            SplitChannels(campaign.Channels),
            campaign.Subject,
            campaign.Message,
            campaign.Status.ToString(),
            campaign
                .Senders.Select(s => new CampaignSenderSelectionResponse(s.Channel.ToString(), s.SenderProfileId))
                .ToList(),
            campaign
                .Contents.Select(c => new CampaignContentResponse(
                    c.Channel.ToString(),
                    c.Subject,
                    c.Title,
                    c.Body,
                    c.InAppExpiresAfterDays,
                    c.InAppAction?.ToString()
                ))
                .ToList(),
            campaign.CreatedAtUtc,
            campaign.UpdatedAtUtc,
            campaign.Purpose?.ToString()
        );

    private static IReadOnlyList<string> SplitChannels(CampaignChannel channels) =>
        Enum.GetValues<CampaignChannel>()
            .Where(c => c != CampaignChannel.None && channels.HasFlag(c))
            .Select(c => c.ToString())
            .ToList();
}
